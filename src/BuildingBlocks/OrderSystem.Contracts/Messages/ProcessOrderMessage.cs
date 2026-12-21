namespace OrderSystem.Contracts.Messages;

public record ProcessOrderMessage(Guid OrderId, string CustomerName, DateTime CreatedAt);
