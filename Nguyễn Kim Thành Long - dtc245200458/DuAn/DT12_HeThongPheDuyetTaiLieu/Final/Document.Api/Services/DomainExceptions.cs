namespace Document.Api.Services;

public abstract class AppDomainException(string message, string code, string? detail = null) : Exception(message)
{
    public string Code { get; } = code;
    public string? Detail { get; } = detail;
}

public sealed class BusinessValidationException(string message, string? detail = null)
    : AppDomainException(message, "VALIDATION_ERROR", detail);

public sealed class ForbiddenOperationException(string message, string? detail = null)
    : AppDomainException(message, "FORBIDDEN", detail);

public sealed class ResourceNotFoundException(string message, string? detail = null)
    : AppDomainException(message, "NOT_FOUND", detail);

public sealed class ConcurrencyConflictException(string message, string? detail = null)
    : AppDomainException(message, "CONCURRENCY_CONFLICT", detail);

public sealed class ServiceUnavailableException(string message, string? detail = null)
    : AppDomainException(message, "SERVICE_UNAVAILABLE", detail);
