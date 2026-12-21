namespace OrderSystem.Contracts.Events;

public record OrderStatusChangedEvent(Guid OrderId, OrderStatus Status, DateTime UpdatedAt);
