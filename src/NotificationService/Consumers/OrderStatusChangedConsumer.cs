using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using NotificationService.Hubs;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Events;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationService.Consumers;

public class OrderStatusChangedConsumer(
    IConfiguration configuration,
    IHubContext<OrderStatusHub> hubContext,
    ILogger<OrderStatusChangedConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var connection = await ConnectWithRetryAsync(stoppingToken);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

            await channel.ExchangeDeclareAsync(
                exchange: RabbitMqNames.OrderEventsExchange,
                type: ExchangeType.Fanout,
                durable: true,
                autoDelete: false,
                arguments: null,
                cancellationToken: stoppingToken);

            await channel.QueueDeclareAsync(
                queue: RabbitMqNames.NotificationStatusQueue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: stoppingToken);

            await channel.QueueBindAsync(
                queue: RabbitMqNames.NotificationStatusQueue,
                exchange: RabbitMqNames.OrderEventsExchange,
                routingKey: string.Empty,
                arguments: null,
                cancellationToken: stoppingToken);

            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, ea) =>
            {
                try
                {
                    var evt = JsonSerializer.Deserialize<OrderStatusChangedEvent>(ea.Body.Span);
                    if (evt is null)
                    {
                        logger.LogWarning("Event khong hop le, bo qua.");
                        await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                        return;
                    }

                    var payload = new
                    {
                        orderId = evt.OrderId,
                        status = evt.Status.ToString(),
                        updatedAt = evt.UpdatedAt
                    };

                    await hubContext.Clients.All.SendAsync("OrderStatusChanged", payload, stoppingToken);
                    logger.LogInformation("Da gui SignalR: Order {OrderId} -> {Status}", evt.OrderId, evt.Status);

                    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Dang tat service
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Loi khi xu ly su kien thong bao deliveryTag={Tag}", ea.DeliveryTag);
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
                }
            };

            await channel.BasicConsumeAsync(
                queue: RabbitMqNames.NotificationStatusQueue,
                autoAck: false,
                consumer: consumer,
                cancellationToken: stoppingToken);

            logger.LogInformation("NotificationService dang lang nghe exchange {Exchange} qua queue {Queue}...",
                RabbitMqNames.OrderEventsExchange, RabbitMqNames.NotificationStatusQueue);

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("NotificationService dang dung lai...");
        }
    }

    private async Task<IConnection> ConnectWithRetryAsync(CancellationToken ct)
    {
        var section = configuration.GetSection("RabbitMq");
        var factory = new ConnectionFactory
        {
            HostName = section["HostName"] ?? "localhost",
            Port = int.TryParse(section["Port"], out var port) ? port : 5672,
            UserName = section["UserName"] ?? "guest",
            Password = section["Password"] ?? "guest"
        };

        var attempt = 0;
        while (true)
        {
            attempt++;
            try
            {
                var conn = await factory.CreateConnectionAsync(ct);
                logger.LogInformation("NotificationService da ket noi RabbitMQ tai {Host}:{Port}", factory.HostName, factory.Port);
                return conn;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var delaySeconds = Math.Min(attempt * 2, 10);
                var jitterMs = Random.Shared.Next(0, 500);
                logger.LogWarning(ex, "Ket noi RabbitMQ that bai (lan {Attempt}). Thu lai sau {Delay}s...", attempt, delaySeconds);
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds) + TimeSpan.FromMilliseconds(jitterMs), ct);
            }
        }
    }
}
