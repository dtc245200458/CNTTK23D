namespace Document.Contracts;

public static class EventBusConstants
{
    public const string ExchangeName = "document.events";
    public const string DeadLetterExchangeName = "document.dlx";
    public const string NotificationsQueueName = "document.notifications.queue";
    public const string NotificationsDlqName = "document.notifications.dlq";
    public const string NotificationsDeadRoutingKey = "document.notifications.dead";
    public const string NotificationsBindingPattern = "document.*";

    public static class RoutingKeys
    {
        public const string Created = "document.created";
        public const string Submitted = "document.submitted";
        public const string Approved = "document.approved";
        public const string Rejected = "document.rejected";
        public const string Revised = "document.revised";
        public const string Cancelled = "document.cancelled";
        public const string Commented = "document.commented";
    }
}
