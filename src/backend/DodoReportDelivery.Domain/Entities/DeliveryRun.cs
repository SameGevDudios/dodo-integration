using DodoReportDelivery.Domain.Enums;

namespace DodoReportDelivery.Domain.Entities;

public class DeliveryRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ReportName { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public string SourceFileName { get; set; } = string.Empty;
    public string OutputFileName { get; set; } = string.Empty;
    public DeliveryRunStatus Status { get; set; } = DeliveryRunStatus.Processing;
    public int TotalPlanned { get; set; }
    public int SucceededCount { get; set; }
    public int FailedCount { get; set; }
    public int SkippedCount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }

    public List<DeliveryAttempt> Attempts { get; set; } = [];
}
