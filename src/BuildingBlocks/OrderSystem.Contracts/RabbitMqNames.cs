namespace OrderSystem.Contracts;

public static class RabbitMqNames
{
    public const string OrderProcessingQueue = "order-processing";
    public const string OrderEventsExchange = "order-events";
    public const string NotificationStatusQueue = "notification-order-status";
    public const string AuditStatusQueue = "audit-order-status";
}
