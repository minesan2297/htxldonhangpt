namespace OrderService.Api.Models;

public record CreateOrderRequest(string CustomerName, List<CreateOrderItemRequest> Items);

public record CreateOrderItemRequest(string ProductName, int Quantity);

public record OrderResponse(
    Guid Id,
    string CustomerName,
    DateTime CreatedAt,
    string Status,
    List<OrderItemResponse> Items);

public record OrderItemResponse(int Id, string ProductName, int Quantity);

public record OrderStatusHistoryResponse(string Status, DateTime ChangedAt);
