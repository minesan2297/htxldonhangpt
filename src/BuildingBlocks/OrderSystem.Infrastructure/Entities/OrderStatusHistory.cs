using OrderSystem.Contracts;

namespace OrderSystem.Infrastructure.Entities;

public class OrderStatusHistory
{
    public long Id { get; set; }
    public Guid OrderId { get; set; }
    public OrderStatus Status { get; set; }
    public DateTime ChangedAt { get; set; }
}
