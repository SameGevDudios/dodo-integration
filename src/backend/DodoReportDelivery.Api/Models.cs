namespace DodoReportDelivery.Api;

public enum DeliveryChannel { Email = 1, Bitrix24 = 2 }
public enum DeliveryRunStatus { Succeeded = 1, PartialFailure = 2, Failed = 3, Ignored = 4, DuplicateSkipped = 5 }
public enum DeliveryAttemptStatus { Accepted = 1, Failed = 2, SkippedDuplicate = 3 }

public sealed class DeliveryRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ReportName { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public string SourceFileName { get; set; } = string.Empty;
    public string OutputFileName { get; set; } = string.Empty;
    public DeliveryRunStatus Status { get; set; }
    public int TotalPlanned { get; set; }
    public int SucceededCount { get; set; }
    public int FailedCount { get; set; }
    public int SkippedCount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public List<DeliveryAttempt> Attempts { get; set; } = [];
}

public sealed class DeliveryAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeliveryRunId { get; set; }
    public DeliveryRun? DeliveryRun { get; set; }
    public string RecipientId { get; set; } = string.Empty;
    public string? RecipientRole { get; set; }
    public DeliveryChannel Channel { get; set; }
    public string Destination { get; set; } = string.Empty;
    public DeliveryAttemptStatus Status { get; set; }
    public string? ExternalMessageId { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset AttemptedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ReportRoutingOptions
{
    public const string SectionName = "ReportRouting";
    public Dictionary<string, List<ReportRecipientRule>> Reports { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ReportRecipientRule
{
    public string RecipientId { get; set; } = string.Empty;
    public string? Role { get; set; }
    public string? Email { get; set; }
    public string? BitrixDialogId { get; set; }
    public List<DeliveryChannel> Channels { get; set; } = [];
}

public sealed class SmtpSettings
{
    public const string SectionName = "Smtp";
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 25;
    public bool UseSsl { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "reports@example.test";
    public string FromName { get; set; } = "Dodo Report Delivery";
}

public sealed class BitrixSettings
{
    public const string SectionName = "Bitrix24";
    public string WebhookBaseUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 30;
}

public sealed class DeliveryModeSettings
{
    public const string SectionName = "Delivery";
    public bool UseMocks { get; set; } = true;
    public bool RequireApiKeyForDiagnostics { get; set; }
    public string? ApiKey { get; set; }
    public bool RequireWebhookAuth { get; set; }
    public string? WebhookSecret { get; set; }
}

public sealed record ResolvedDeliveryTarget(string RecipientId, string? RecipientRole, DeliveryChannel Channel, string Destination);
public sealed record ConvertedWorkbook(string FileName, byte[] Content, int RowCount, int ColumnCount);

public sealed record ChannelDeliveryResult(bool IsSuccess, string? ExternalMessageId = null, string? ErrorCode = null, string? ErrorMessage = null)
{
    public static ChannelDeliveryResult Success(string? externalMessageId = null) => new(true, externalMessageId);
    public static ChannelDeliveryResult Failure(string errorCode, string errorMessage) => new(false, null, errorCode, errorMessage);
}

public sealed record DeliveryAttemptDto(
    Guid Id, string RecipientId, string? RecipientRole, string Channel, string Destination,
    string Status, string? ExternalMessageId, string? ErrorCode, string? ErrorMessage, DateTimeOffset AttemptedAtUtc);

public sealed record DeliveryRunDetailDto(
    Guid Id, string ReportName, string PayloadHash, string SourceFileName, string OutputFileName,
    string Status, int TotalPlanned, int SucceededCount, int FailedCount, int SkippedCount,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc, IReadOnlyList<DeliveryAttemptDto>? Attempts = null);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Total, int Offset, int Limit);

public static class DeliveryMappingExtensions
{
    public static DeliveryRunDetailDto ToDto(this DeliveryRun run, bool includeAttempts = true) => new(
        run.Id, run.ReportName, run.PayloadHash, run.SourceFileName, run.OutputFileName,
        run.Status.ToString(), run.TotalPlanned, run.SucceededCount, run.FailedCount,
        run.SkippedCount, run.CreatedAtUtc, run.CompletedAtUtc,
        includeAttempts ? run.Attempts.Select(a => new DeliveryAttemptDto(
            a.Id, a.RecipientId, a.RecipientRole, a.Channel.ToString(), a.Destination,
            a.Status.ToString(), a.ExternalMessageId, a.ErrorCode, a.ErrorMessage, a.AttemptedAtUtc)).ToList() : null);
}
