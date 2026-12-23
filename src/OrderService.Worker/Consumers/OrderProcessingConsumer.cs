using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Events;
using OrderSystem.Contracts.Messages;
using OrderSystem.Infrastructure.Data;
using OrderSystem.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace OrderService.Worker.Consumers;

public class OrderProcessingConsumer(
    IServiceScopeFactory scopeFactory,
    RabbitMqConnectionProvider rabbitProvider,
    ILogger<OrderProcessingConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var connection = await rabbitProvider.GetConnectionAsync(maxRetries: int.MaxValue, cancellationToken: stoppingToken);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

            await channel.QueueDeclareAsync(
                queue: RabbitMqNames.OrderProcessingQueue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: stoppingToken);

            await channel.ExchangeDeclareAsync(
                exchange: RabbitMqNames.OrderEventsExchange,
                type: ExchangeType.Fanout,
                durable: true,
                autoDelete: false,
                arguments: null,
                cancellationToken: stoppingToken);

            await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, ea) =>
            {
                try
                {
                    var message = JsonSerializer.Deserialize<ProcessOrderMessage>(ea.Body.Span);
                    if (message is null)
                    {
                        logger.LogWarning("Message khong hop le, bo qua.");
                        await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                        return;
                    }

                    await ProcessOrderAsync(message, channel, stoppingToken);
                    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Dang tat service, khong ACK de message quay lai queue
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Loi khi xu ly message deliveryTag={Tag}", ea.DeliveryTag);
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
                }
            };

            await channel.BasicConsumeAsync(
                queue: RabbitMqNames.OrderProcessingQueue,
                autoAck: false,
                consumer: consumer,
                cancellationToken: stoppingToken);

            logger.LogInformation("OrderService.Worker dang lang nghe queue {Queue}...", RabbitMqNames.OrderProcessingQueue);

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("OrderService.Worker dang dung lai...");
        }
    }

    private async Task ProcessOrderAsync(ProcessOrderMessage message, IChannel channel, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == message.OrderId, ct);
        if (order is null)
        {
            logger.LogWarning("Khong tim thay don hang {OrderId} trong DB.", message.OrderId);
            return;
        }

        // Idempotency: bo qua neu don da xu ly xong
        if (order.Status is OrderStatus.Completed or OrderStatus.Failed)
        {
            logger.LogInformation("Don hang {OrderId} da o trang thai {Status}, bo qua.", order.Id, order.Status);
            return;
        }

        order.Status = OrderStatus.Processing;
        await db.SaveChangesAsync(ct);
        await PublishStatusEventAsync(channel, order.Id, order.Status, ct);
        logger.LogInformation("Don hang {OrderId} -> Processing", order.Id);

        // Gia lap tac vu cham (thanh toan / dong goi 3 giay)
        await Task.Delay(TimeSpan.FromSeconds(3), ct);

        // Gia lap tinh huong that bai neu ten khach chua chu "fail"
        order.Status = order.CustomerName.Contains("fail", StringComparison.OrdinalIgnoreCase)
            ? OrderStatus.Failed
            : OrderStatus.Completed;

        await db.SaveChangesAsync(ct);
        await PublishStatusEventAsync(channel, order.Id, order.Status, ct);
        logger.LogInformation("Don hang {OrderId} -> {Status}", order.Id, order.Status);
    }

    private static async Task PublishStatusEventAsync(IChannel channel, Guid orderId, OrderStatus status, CancellationToken ct)
    {
        var evt = new OrderStatusChangedEvent(orderId, status, DateTime.UtcNow);
        var body = JsonSerializer.SerializeToUtf8Bytes(evt);
        var props = new BasicProperties { Persistent = true };

        await channel.BasicPublishAsync(
            exchange: RabbitMqNames.OrderEventsExchange,
            routingKey: string.Empty,
            mandatory: false,
            basicProperties: props,
            body: body,
            cancellationToken: ct);
    }
}
