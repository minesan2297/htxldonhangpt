using Microsoft.EntityFrameworkCore;
using OrderService.Api.Models;
using OrderSystem.Contracts;
using OrderSystem.Infrastructure.Data;
using OrderSystem.Infrastructure.Entities;

namespace OrderService.Api.Endpoints;

public static class OrderEndpoints
{
    public static void MapOrderEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/orders");

        group.MapPost("/", async (CreateOrderRequest request, OrderDbContext db) =>
        {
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
            await db.SaveChangesAsync();

            var response = ToResponse(order);
            return Results.Created($"/orders/{order.Id}", response);
        });

        group.MapGet("/", async (OrderDbContext db) =>
        {
            var orders = await db.Orders
                .Include(o => o.Items)
                .OrderByDescending(o => o.CreatedAt)
                .ToListAsync();

            return Results.Ok(orders.Select(ToResponse));
        });

        group.MapGet("/{id:guid}", async (Guid id, OrderDbContext db) =>
        {
            var order = await db.Orders
                .Include(o => o.Items)
                .FirstOrDefaultAsync(o => o.Id == id);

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
