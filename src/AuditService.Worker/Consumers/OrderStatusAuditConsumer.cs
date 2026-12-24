using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Events;
using OrderSystem.Infrastructure.Data;
using OrderSystem.Infrastructure.Entities;
using OrderSystem.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace AuditService.Worker.Consumers;

public class OrderStatusAuditConsumer(
    IServiceScopeFactory scopeFactory,
    RabbitMqConnectionProvider rabbitProvider,
    ILogger<OrderStatusAuditConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WaitForMigrationsAsync(stoppingToken);

            var connection = await rabbitProvider.GetConnectionAsync(maxRetries: int.MaxValue, cancellationToken: stoppingToken);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

            await channel.ExchangeDeclareAsync(
                exchange: RabbitMqNames.OrderEventsExchange,
                type: ExchangeType.Fanout,
                durable: true,
                autoDelete: false,
                arguments: null,
                cancellationToken: stoppingToken);

            await channel.QueueDeclareAsync(
                queue: RabbitMqNames.AuditStatusQueue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: stoppingToken);

            await channel.QueueBindAsync(
                queue: RabbitMqNames.AuditStatusQueue,
                exchange: RabbitMqNames.OrderEventsExchange,
                routingKey: string.Empty,
                arguments: null,
                cancellationToken: stoppingToken);

            await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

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

                    await SaveHistoryAsync(evt, stoppingToken);
                    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Dang tat service, khong ACK de message quay lai queue
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Loi khi ghi lich su cho deliveryTag={Tag}", ea.DeliveryTag);
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
                }
            };

            await channel.BasicConsumeAsync(
                queue: RabbitMqNames.AuditStatusQueue,
                autoAck: false,
                consumer: consumer,
                cancellationToken: stoppingToken);

            logger.LogInformation("AuditService.Worker dang lang nghe exchange {Exchange} qua queue {Queue}...",
                RabbitMqNames.OrderEventsExchange, RabbitMqNames.AuditStatusQueue);

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("AuditService.Worker dang dung lai...");
        }
    }

    private async Task WaitForMigrationsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
                var pending = await db.Database.GetPendingMigrationsAsync(ct);
                if (!pending.Any())
                    return;

                logger.LogInformation("Dang cho OrderService.Api ap dung migration...");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Chua kiem tra duoc migration trong DB. Dang cho OrderService.Api...");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    private async Task SaveHistoryAsync(OrderStatusChangedEvent evt, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();

        var changedAt = evt.UpdatedAt.Kind == DateTimeKind.Utc
            ? evt.UpdatedAt
            : DateTime.SpecifyKind(evt.UpdatedAt, DateTimeKind.Utc);

        var exists = await db.OrderStatusHistories.AnyAsync(
            h => h.OrderId == evt.OrderId && h.Status == evt.Status && h.ChangedAt == changedAt,
            ct);

        if (exists)
        {
            logger.LogInformation("Su kien da ghi, bo qua: Order {OrderId} -> {Status}", evt.OrderId, evt.Status);
            return;
        }

        db.OrderStatusHistories.Add(new OrderStatusHistory
        {
            OrderId = evt.OrderId,
            Status = evt.Status,
            ChangedAt = changedAt
        });

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Da ghi lich su: Order {OrderId} -> {Status}", evt.OrderId, evt.Status);
    }
}
