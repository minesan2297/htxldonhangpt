namespace OrderSystem.Infrastructure.Entities;

public class OrderItem
{
    public int Id { get; set; }
    public Guid OrderId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public int Quantity { get; set; }

    public Order? Order { get; set; }
}
