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

            var message = new ProcessOrderMessage(order.Id, order.CustomerName, order.CreatedAt);
            var connection = await rabbitProvider.GetConnectionAsync(ct);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);

            await channel.QueueDeclareAsync(
                queue: RabbitMqNames.OrderProcessingQueue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: ct);

            var body = JsonSerializer.SerializeToUtf8Bytes(message);
            var props = new BasicProperties { Persistent = true };

            await channel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: RabbitMqNames.OrderProcessingQueue,
                mandatory: false,
                basicProperties: props,
                body: body,
                cancellationToken: ct);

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
    }

    private static OrderResponse ToResponse(Order order) => new(
        order.Id,
        order.CustomerName,
        order.CreatedAt,
        order.Status.ToString(),
        order.Items.Select(i => new OrderItemResponse(i.Id, i.ProductName, i.Quantity)).ToList()
    );
}
