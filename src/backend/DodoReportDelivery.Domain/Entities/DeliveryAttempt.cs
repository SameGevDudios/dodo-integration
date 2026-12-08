using DodoReportDelivery.Domain.Enums;

namespace DodoReportDelivery.Domain.Entities;

public class DeliveryAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeliveryRunId { get; set; }
    public string RecipientId { get; set; } = string.Empty;
    public string? RecipientRole { get; set; }
    public DeliveryChannel Channel { get; set; }
    public string Destination { get; set; } = string.Empty;
    public DeliveryAttemptStatus Status { get; set; }
    public string? ExternalMessageId { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset AttemptedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DeliveryRun? DeliveryRun { get; set; }
}
