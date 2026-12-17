namespace Document.Contracts;

public enum DocumentStatus
{
    Draft,
    Submitted,
    Approved,
    Rejected,
    Cancelled
}

public enum DocumentPriority
{
    Low,
    Normal,
    High,
    Urgent
}

public enum OutboxStatus
{
    Pending,
    Published,
    Failed
}

public enum NotificationChannel
{
    InApp,
    SignalR,
    EmailMock
}
