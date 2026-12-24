using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrderService.Api.Models;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Messages;
using OrderSystem.Infrastructure.Data;
using OrderSystem.Infrastructure.Entities;
using OrderSystem.Infrastructure.Messaging;
using RabbitMQ.Client;

namespace OrderService.Api.Endpoints;

public static class OrderEndpoints
{
    public static void MapOrderEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/orders");

        group.MapPost("/", async (
            CreateOrderRequest request,
            OrderDbContext db,
            RabbitMqConnectionProvider rabbitProvider,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var logger = loggerFactory.CreateLogger("OrderEndpoints");

            if (string.IsNullOrWhiteSpace(request.CustomerName))
                return Results.BadRequest(new { error = "Ten khach hang khong duoc de trong." });

            if (request.Items is null || request.Items.Count == 0)
                return Results.BadRequest(new { error = "Don hang phai co it nhat 1 san pham." });

            if (request.Items.Any(i => string.IsNullOrWhiteSpace(i.ProductName) || i.Quantity <= 0))
                return Results.BadRequest(new { error = "Ten san pham khong duoc trong va so luong phai lon hon 0." });

            IConnection connection;
            IChannel channel;
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                connection = await rabbitProvider.GetConnectionAsync(maxRetries: 2, cancellationToken: timeoutCts.Token);
                channel = await connection.CreateChannelAsync(cancellationToken: timeoutCts.Token);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Khong the ket noi RabbitMQ khi tao don hang.");
                return Results.Json(
                    new { error = "He thong hang doi (RabbitMQ) tam thoi gian doan. Vui long thu lai sau." },
                    statusCode: 503);
            }

            await using var rabbitChannel = channel;

            var order = new Order
            {
                Id = Guid.NewGuid(),
                CustomerName = request.CustomerName.Trim(),
                CreatedAt = DateTime.UtcNow,
                Status = OrderStatus.Pending,
                Items = request.Items.Select(i => new OrderItem
                {
                    ProductName = i.ProductName.Trim(),
                    Quantity = i.Quantity
                }).ToList()
            };

            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);

            try
            {
                var message = new ProcessOrderMessage(order.Id, order.CustomerName, order.CreatedAt);

                await rabbitChannel.QueueDeclareAsync(
                    queue: RabbitMqNames.OrderProcessingQueue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: null,
                    cancellationToken: ct);

                var body = JsonSerializer.SerializeToUtf8Bytes(message);
                var props = new BasicProperties { Persistent = true };

                await rabbitChannel.BasicPublishAsync(
                    exchange: string.Empty,
                    routingKey: RabbitMqNames.OrderProcessingQueue,
                    mandatory: false,
                    basicProperties: props,
                    body: body,
                    cancellationToken: ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Da luu don {OrderId} nhung gui RabbitMQ that bai.", order.Id);
                return Results.Json(
                    new { error = "Khong gui duoc yeu cau xu ly vao RabbitMQ.", orderId = order.Id },
                    statusCode: 503);
            }

            logger.LogInformation("Da tao don {OrderId} va day vao queue {Queue}", order.Id, RabbitMqNames.OrderProcessingQueue);

            return Results.Created($"/orders/{order.Id}", ToResponse(order));
        });

        group.MapGet("/", async (OrderDbContext db, CancellationToken ct) =>
        {
            var orders = await db.Orders
                .Include(o => o.Items)
                .OrderByDescending(o => o.CreatedAt)
                .ToListAsync(ct);

            return Results.Ok(orders.Select(ToResponse));
        });

        group.MapGet("/{id:guid}", async (Guid id, OrderDbContext db, CancellationToken ct) =>
        {
            var order = await db.Orders
                .Include(o => o.Items)
                .FirstOrDefaultAsync(o => o.Id == id, ct);

            if (order is null)
                return Results.NotFound(new { error = "Khong tim thay don hang." });

            return Results.Ok(ToResponse(order));
        });

        group.MapGet("/{id:guid}/history", async (Guid id, OrderDbContext db, CancellationToken ct) =>
        {
            var exists = await db.Orders.AnyAsync(o => o.Id == id, ct);
            if (!exists)
                return Results.NotFound(new { error = "Khong tim thay don hang." });

            var history = await db.OrderStatusHistories
                .Where(h => h.OrderId == id)
                .OrderBy(h => h.ChangedAt)
                .ToListAsync(ct);

            var response = history
                .Select(h => new OrderStatusHistoryResponse(h.Status.ToString(), h.ChangedAt))
                .ToList();

            return Results.Ok(response);
        });
    }

    private static OrderResponse ToResponse(Order order) => new(
        order.Id,
        order.CustomerName,
        order.CreatedAt,
        order.Status.ToString(),
        order.Items.Select(i => new OrderItemResponse(i.Id, i.ProductName, i.Quantity)).ToList()
    );
}
