using DodoReportDelivery.Domain.Entities;

namespace DodoReportDelivery.Application.DTOs;

public sealed record DeliveryAttemptDto(
    Guid Id,
    string RecipientId,
    string? RecipientRole,
    string Channel,
    string Destination,
    string Status,
    string? ExternalMessageId,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset AttemptedAtUtc);

public sealed record DeliveryRunSummaryDto(
    Guid Id,
    string ReportName,
    string PayloadHash,
    string SourceFileName,
    string OutputFileName,
    string Status,
    int TotalPlanned,
    int SucceededCount,
    int FailedCount,
    int SkippedCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CompletedAtUtc);

public sealed record DeliveryRunDetailDto(
    Guid Id,
    string ReportName,
    string PayloadHash,
    string SourceFileName,
    string OutputFileName,
    string Status,
    int TotalPlanned,
    int SucceededCount,
    int FailedCount,
    int SkippedCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    IReadOnlyList<DeliveryAttemptDto> Attempts);

public sealed record PagedDeliveryRunsDto(
    IReadOnlyList<DeliveryRunSummaryDto> Items,
    int Offset,
    int Limit,
    int Total);

public static class DeliveryDtoMapper
{
    public static DeliveryRunSummaryDto ToSummaryDto(this DeliveryRun run) => new(
        run.Id,
        run.ReportName,
        run.PayloadHash,
        run.SourceFileName,
        run.OutputFileName,
        run.Status.ToString(),
        run.TotalPlanned,
        run.SucceededCount,
        run.FailedCount,
        run.SkippedCount,
        run.CreatedAtUtc,
        run.CompletedAtUtc);

    public static DeliveryRunDetailDto ToDetailDto(this DeliveryRun run) => new(
        run.Id,
        run.ReportName,
        run.PayloadHash,
        run.SourceFileName,
        run.OutputFileName,
        run.Status.ToString(),
        run.TotalPlanned,
        run.SucceededCount,
        run.FailedCount,
        run.SkippedCount,
        run.CreatedAtUtc,
        run.CompletedAtUtc,
        run.Attempts.Select(a => new DeliveryAttemptDto(
            a.Id,
            a.RecipientId,
            a.RecipientRole,
            a.Channel.ToString(),
            a.Destination,
            a.Status.ToString(),
            a.ExternalMessageId,
            a.ErrorCode,
            a.ErrorMessage,
            a.AttemptedAtUtc)).ToList());
}
