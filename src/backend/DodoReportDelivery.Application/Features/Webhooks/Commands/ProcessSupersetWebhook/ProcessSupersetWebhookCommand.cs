using System.Security.Cryptography;
using System.Text;
using DodoReportDelivery.Application.Common.Interfaces;
using DodoReportDelivery.Application.Common.Models;
using DodoReportDelivery.Application.DTOs;
using DodoReportDelivery.Domain.Entities;
using DodoReportDelivery.Domain.Enums;
using DodoReportDelivery.Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace DodoReportDelivery.Application.Features.Webhooks.Commands.ProcessSupersetWebhook;

public sealed record ProcessSupersetWebhookCommand(
    string ReportName,
    byte[] CsvBytes,
    string SourceFileName,
    string? HeaderJson = null) : IRequest<Result<DeliveryRunDetailDto>>;

public sealed class ProcessSupersetWebhookCommandValidator : AbstractValidator<ProcessSupersetWebhookCommand>
{
    public ProcessSupersetWebhookCommandValidator()
    {
        RuleFor(x => x.ReportName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.CsvBytes).NotNull().Must(b => b.Length > 0).WithMessage("CSV attachment cannot be empty.");
        RuleFor(x => x.SourceFileName).NotEmpty().MaximumLength(255);
    }
}

public sealed class ProcessSupersetWebhookCommandHandler(
    IReportRoutingProvider routingProvider,
    ICsvToXlsxConverter csvConverter,
    IEmailDeliveryService emailService,
    IBitrixDeliveryService bitrixService,
    IDeliveryRunRepository repository,
    ILogger<ProcessSupersetWebhookCommandHandler> logger)
    : IRequestHandler<ProcessSupersetWebhookCommand, Result<DeliveryRunDetailDto>>
{
    public async Task<Result<DeliveryRunDetailDto>> Handle(
        ProcessSupersetWebhookCommand request,
        CancellationToken cancellationToken)
    {
        var reportName = SanitizeSingleLine(request.ReportName);
        var sourceFileName = SanitizeSingleLine(request.SourceFileName);
        var payloadHash = ComputePayloadHash(reportName, request.CsvBytes);
        var targets = routingProvider.GetTargets(reportName);

        if (targets is null || targets.Count == 0)
        {
            var ignoredRun = new DeliveryRun
            {
                ReportName = reportName,
                PayloadHash = payloadHash,
                SourceFileName = sourceFileName,
                OutputFileName = string.Empty,
                Status = DeliveryRunStatus.Ignored,
                CompletedAtUtc = DateTimeOffset.UtcNow
            };
            await repository.AddAsync(ignoredRun, cancellationToken);
            await repository.SaveChangesAsync(cancellationToken);

            logger.LogWarning("Report {ReportName} has no routing rule; delivery skipped (RunId={RunId})", reportName, ignoredRun.Id);
            return Result<DeliveryRunDetailDto>.Success(ignoredRun.ToDetailDto(), 200);
        }

        ConvertedWorkbook workbook;
        try
        {
            workbook = csvConverter.Convert(request.CsvBytes, sourceFileName);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to parse CSV for report {ReportName}", reportName);
            return Result<DeliveryRunDetailDto>.Failure($"Invalid CSV payload: {ex.Message}", 400);
        }

        var acceptedKeys = await repository.GetAcceptedKeysByPayloadHashAsync(payloadHash, cancellationToken);
        var run = new DeliveryRun
        {
            ReportName = reportName,
            PayloadHash = payloadHash,
            SourceFileName = sourceFileName,
            OutputFileName = workbook.FileName,
            TotalPlanned = targets.Count
        };

        foreach (var target in targets)
        {
            var attempt = await ExecuteTargetAsync(run.Id, reportName, workbook, target, acceptedKeys, cancellationToken);
            run.Attempts.Add(attempt);

            switch (attempt.Status)
            {
                case DeliveryAttemptStatus.Accepted:
                    run.SucceededCount++;
                    break;
                case DeliveryAttemptStatus.SkippedDuplicate:
                    run.SkippedCount++;
                    break;
                case DeliveryAttemptStatus.Failed:
                    run.FailedCount++;
                    break;
            }
        }

        var (status, httpStatus) = ResolveRunOutcome(run);
        run.Status = status;
        run.CompletedAtUtc = DateTimeOffset.UtcNow;

        await repository.AddAsync(run, cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Processed report {ReportName} (RunId={RunId}, Status={Status}, Succeeded={Succeeded}, Failed={Failed}, Skipped={Skipped})",
            run.ReportName, run.Id, run.Status, run.SucceededCount, run.FailedCount, run.SkippedCount);

        return Result<DeliveryRunDetailDto>.Success(run.ToDetailDto(), httpStatus);
    }

    private async Task<DeliveryAttempt> ExecuteTargetAsync(
        Guid runId,
        string reportName,
        ConvertedWorkbook workbook,
        ResolvedDeliveryTarget target,
        IReadOnlySet<(string RecipientId, DeliveryChannel Channel)> acceptedKeys,
        CancellationToken cancellationToken)
    {
        if (acceptedKeys.Contains((target.RecipientId, target.Channel)))
        {
            return new DeliveryAttempt
            {
                DeliveryRunId = runId,
                RecipientId = target.RecipientId,
                RecipientRole = target.RecipientRole,
                Channel = target.Channel,
                Destination = target.Destination,
                Status = DeliveryAttemptStatus.SkippedDuplicate,
                AttemptedAtUtc = DateTimeOffset.UtcNow
            };
        }

        ChannelDeliveryResult result;
        try
        {
            result = target.Channel switch
            {
                DeliveryChannel.Email => await emailService.SendAsync(
                    target.Destination,
                    $"Отчёт: {reportName}",
                    $"Во вложении регулярный отчёт «{reportName}» ({workbook.RowCount} строк).",
                    workbook.FileName,
                    workbook.Content,
                    cancellationToken),
                DeliveryChannel.Bitrix24 => await bitrixService.SendFileAsync(
                    target.Destination,
                    reportName,
                    workbook.FileName,
                    workbook.Content,
                    cancellationToken),
                _ => ChannelDeliveryResult.Failure("UNSUPPORTED_CHANNEL", $"Channel {target.Channel} is not supported.")
            };
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Unhandled delivery error ({ExceptionType}) for RunId={RunId}, Recipient={RecipientId}, Channel={Channel}",
                ex.GetType().Name, runId, target.RecipientId, target.Channel);
            result = ChannelDeliveryResult.Failure("UNHANDLED_EXCEPTION", ex.GetType().Name);
        }

        if (!result.IsSuccess)
        {
            logger.LogWarning(
                "Delivery failed for RunId={RunId}, Recipient={RecipientId}, Channel={Channel}, Destination={Destination}, ErrorCode={ErrorCode}, Error={Error}",
                runId, target.RecipientId, target.Channel, target.Destination, result.ErrorCode, result.ErrorMessage);
        }

        return new DeliveryAttempt
        {
            DeliveryRunId = runId,
            RecipientId = target.RecipientId,
            RecipientRole = target.RecipientRole,
            Channel = target.Channel,
            Destination = target.Destination,
            Status = result.IsSuccess ? DeliveryAttemptStatus.Accepted : DeliveryAttemptStatus.Failed,
            ExternalMessageId = result.ExternalMessageId,
            ErrorCode = result.ErrorCode,
            ErrorMessage = result.ErrorMessage,
            AttemptedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private static (DeliveryRunStatus Status, int HttpStatus) ResolveRunOutcome(DeliveryRun run)
    {
        if (run.FailedCount == 0 && run.SucceededCount == 0 && run.SkippedCount > 0)
            return (DeliveryRunStatus.DuplicateSkipped, 200);
        if (run.FailedCount == 0)
            return (DeliveryRunStatus.Succeeded, 200);
        if (run.SucceededCount > 0 || run.SkippedCount > 0)
            return (DeliveryRunStatus.PartialFailure, 207);
        return (DeliveryRunStatus.Failed, 502);
    }

    private static string SanitizeSingleLine(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.Trim())
        {
            if (!char.IsControl(ch))
                sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string ComputePayloadHash(string reportName, byte[] csvBytes)
    {
        var prefix = Encoding.UTF8.GetBytes($"{reportName}\n");
        var combined = new byte[prefix.Length + csvBytes.Length];
        Buffer.BlockCopy(prefix, 0, combined, 0, prefix.Length);
        Buffer.BlockCopy(csvBytes, 0, combined, prefix.Length, csvBytes.Length);
        return Convert.ToHexString(SHA256.HashData(combined)).ToLowerInvariant();
    }
}
