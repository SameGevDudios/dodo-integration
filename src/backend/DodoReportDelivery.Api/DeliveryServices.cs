using System.Net.Http.Json;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DodoReportDelivery.Mocks;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using MailKitSmtpClient = MailKit.Net.Smtp.SmtpClient;

namespace DodoReportDelivery.Api;

public interface IReportRoutingProvider
{
    IReadOnlyList<ResolvedDeliveryTarget>? GetTargets(string reportName);
}

public interface IEmailDeliveryService
{
    Task<ChannelDeliveryResult> SendAsync(string toEmail, string subject, string bodyText, string attachmentFileName, byte[] attachmentBytes, CancellationToken cancellationToken = default);
}

public interface IBitrixDeliveryService
{
    Task<ChannelDeliveryResult> SendFileAsync(string dialogId, string message, string fileName, byte[] fileBytes, CancellationToken cancellationToken = default);
}

public sealed class ConfigReportRoutingProvider(IOptionsMonitor<ReportRoutingOptions> options) : IReportRoutingProvider
{
    public IReadOnlyList<ResolvedDeliveryTarget>? GetTargets(string reportName)
    {
        if (string.IsNullOrWhiteSpace(reportName) || !options.CurrentValue.Reports.TryGetValue(reportName, out var rules))
            return null;

        var targets = new List<ResolvedDeliveryTarget>();
        foreach (var rule in rules)
        {
            foreach (var channel in rule.Channels.Distinct())
            {
                var destination = channel switch
                {
                    DeliveryChannel.Email => rule.Email,
                    DeliveryChannel.Bitrix24 => rule.BitrixDialogId,
                    _ => null
                };
                if (!string.IsNullOrWhiteSpace(destination))
                    targets.Add(new ResolvedDeliveryTarget(rule.RecipientId, rule.Role, channel, destination));
            }
        }
        return targets;
    }
}

public sealed class SmtpEmailDeliveryService(IOptions<SmtpSettings> smtpOptions, IOptions<DeliveryModeSettings> deliveryOptions) : IEmailDeliveryService
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public async Task<ChannelDeliveryResult> SendAsync(string toEmail, string subject, string bodyText, string attachmentFileName, byte[] attachmentBytes, CancellationToken cancellationToken = default)
    {
        var smtp = smtpOptions.Value;
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(smtp.FromName, smtp.FromAddress));
        message.To.Add(MailboxAddress.Parse(toEmail));
        message.Subject = subject;
        var builder = new BodyBuilder { TextBody = bodyText };
        builder.Attachments.Add(attachmentFileName, attachmentBytes, ContentType.Parse(XlsxContentType));
        message.Body = builder.ToMessageBody();

        if (deliveryOptions.Value.UseMocks)
        {
            try
            {
                using var serialized = new MemoryStream();
                await message.WriteToAsync(serialized, cancellationToken);
                var mockClient = new DeliveryMockSmtpClient(smtp.Host, smtp.Port);
                await mockClient.SendMailAsync(smtp.FromAddress, [toEmail], subject, serialized.ToArray(), cancellationToken);
                return ChannelDeliveryResult.Success($"mock-smtp:{message.MessageId}");
            }
            catch (SmtpException ex) { return ChannelDeliveryResult.Failure(((int)ex.StatusCode).ToString(), ex.Message); }
            catch (Exception ex) { return ChannelDeliveryResult.Failure("SMTP_MOCK_ERROR", ex.Message); }
        }

        try
        {
            using var client = new MailKitSmtpClient();
            var socketOptions = smtp.UseSsl ? (smtp.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls) : SecureSocketOptions.None;
            await client.ConnectAsync(smtp.Host, smtp.Port, socketOptions, cancellationToken);
            if (!string.IsNullOrWhiteSpace(smtp.Username))
                await client.AuthenticateAsync(smtp.Username, smtp.Password ?? string.Empty, cancellationToken);
            var response = await client.SendAsync(message, cancellationToken);
            await client.DisconnectAsync(quit: true, cancellationToken);
            return ChannelDeliveryResult.Success(string.IsNullOrWhiteSpace(response) ? message.MessageId : response);
        }
        catch (Exception ex) { return ChannelDeliveryResult.Failure("SMTP_ERROR", ex.Message); }
    }
}

public sealed partial class BitrixDeliveryService(IHttpClientFactory httpClientFactory, IOptions<BitrixSettings> bitrixOptions) : IBitrixDeliveryService
{
    public const string HttpClientName = "Bitrix24";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public async Task<ChannelDeliveryResult> SendFileAsync(string dialogId, string message, string fileName, byte[] fileBytes, CancellationToken cancellationToken = default)
    {
        var baseUrl = bitrixOptions.Value.WebhookBaseUrl?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
            return ChannelDeliveryResult.Failure("BITRIX_CONFIG_MISSING", "Bitrix24 webhook URL is not configured.");

        var payload = new { dialogId, fields = new { name = fileName, content = Convert.ToBase64String(fileBytes), message } };
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.PostAsJsonAsync($"{baseUrl}/im.v2.File.upload", payload, JsonOptions, cancellationToken);
            var rawBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var (code, desc) = TryExtractJson(rawBody, root => (
                    root.TryGetProperty("error", out var e) ? e.GetString() : null,
                    root.TryGetProperty("error_description", out var d) ? d.GetString() : null));
                return ChannelDeliveryResult.Failure(code ?? ((int)response.StatusCode).ToString(), RedactSecret(desc, baseUrl) ?? $"Bitrix24 returned HTTP {(int)response.StatusCode}");
            }
            var msgId = TryExtractJson(rawBody, root => root.TryGetProperty("result", out var r) && r.TryGetProperty("messageId", out var m) ? m.ToString() : null);
            return ChannelDeliveryResult.Success(msgId);
        }
        catch (Exception ex) { return ChannelDeliveryResult.Failure("BITRIX_REQUEST_ERROR", ex.GetType().Name); }
    }

    private static T? TryExtractJson<T>(string json, Func<JsonElement, T> selector)
    {
        try { using var doc = JsonDocument.Parse(json); return selector(doc.RootElement); }
        catch (JsonException) { return default; }
    }

    private static string? RedactSecret(string? text, string baseUrl) =>
        string.IsNullOrEmpty(text) ? text : BitrixWebhookPathRegex().Replace(text.Replace(baseUrl, "[REDACTED]", StringComparison.OrdinalIgnoreCase), "/rest/$1/[REDACTED]");

    [GeneratedRegex(@"/rest/(\d+)/[^/\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex BitrixWebhookPathRegex();
}

public sealed class ReportDeliveryService(
    IReportRoutingProvider routingProvider,
    ICsvToXlsxConverter csvConverter,
    IEmailDeliveryService emailService,
    IBitrixDeliveryService bitrixService,
    IDeliveryRunRepository repository,
    ILogger<ReportDeliveryService> logger)
{
    public async Task<(int StatusCode, DeliveryRunDetailDto? Detail, string? Error)> ProcessAsync(
        string reportName, byte[] csvBytes, string sourceFileName, CancellationToken cancellationToken = default)
    {
        reportName = SanitizeSingleLine(reportName);
        sourceFileName = SanitizeSingleLine(sourceFileName);
        var payloadHash = ComputePayloadHash(reportName, csvBytes);
        var targets = routingProvider.GetTargets(reportName);

        if (targets is null || targets.Count == 0)
        {
            var ignoredRun = new DeliveryRun
            {
                ReportName = reportName, PayloadHash = payloadHash, SourceFileName = sourceFileName,
                OutputFileName = string.Empty, Status = DeliveryRunStatus.Ignored, CompletedAtUtc = DateTimeOffset.UtcNow
            };
            await repository.AddAsync(ignoredRun, cancellationToken);
            await repository.SaveChangesAsync(cancellationToken);
            logger.LogWarning("Report {ReportName} has no routing rule; delivery skipped (RunId={RunId})", reportName, ignoredRun.Id);
            return (200, ignoredRun.ToDto(), null);
        }

        ConvertedWorkbook workbook;
        try { workbook = csvConverter.Convert(csvBytes, sourceFileName); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to parse CSV for report {ReportName}", reportName);
            return (400, null, $"Invalid CSV payload: {ex.Message}");
        }

        var acceptedKeys = await repository.GetAcceptedKeysByPayloadHashAsync(payloadHash, cancellationToken);
        var run = new DeliveryRun { ReportName = reportName, PayloadHash = payloadHash, SourceFileName = sourceFileName, OutputFileName = workbook.FileName, TotalPlanned = targets.Count };

        foreach (var target in targets)
        {
            var attempt = await ExecuteTargetAsync(run.Id, reportName, workbook, target, acceptedKeys, cancellationToken);
            run.Attempts.Add(attempt);
            if (attempt.Status == DeliveryAttemptStatus.Accepted) run.SucceededCount++;
            else if (attempt.Status == DeliveryAttemptStatus.SkippedDuplicate) run.SkippedCount++;
            else run.FailedCount++;
        }

        var (status, httpStatus) = ResolveRunOutcome(run);
        run.Status = status;
        run.CompletedAtUtc = DateTimeOffset.UtcNow;
        await repository.AddAsync(run, cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Processed report {ReportName} (RunId={RunId}, Status={Status}, Succeeded={Succeeded}, Failed={Failed}, Skipped={Skipped})",
            run.ReportName, run.Id, run.Status, run.SucceededCount, run.FailedCount, run.SkippedCount);
        return (httpStatus, run.ToDto(), null);
    }

    private async Task<DeliveryAttempt> ExecuteTargetAsync(
        Guid runId, string reportName, ConvertedWorkbook workbook, ResolvedDeliveryTarget target,
        IReadOnlySet<(string RecipientId, DeliveryChannel Channel)> acceptedKeys, CancellationToken cancellationToken)
    {
        var attempt = new DeliveryAttempt
        {
            DeliveryRunId = runId, RecipientId = target.RecipientId, RecipientRole = target.RecipientRole,
            Channel = target.Channel, Destination = target.Destination, AttemptedAtUtc = DateTimeOffset.UtcNow
        };
        if (acceptedKeys.Contains((target.RecipientId, target.Channel)))
        {
            attempt.Status = DeliveryAttemptStatus.SkippedDuplicate;
            return attempt;
        }

        ChannelDeliveryResult result;
        try
        {
            result = target.Channel switch
            {
                DeliveryChannel.Email => await emailService.SendAsync(target.Destination, $"Отчёт: {reportName}", $"Во вложении регулярный отчёт «{reportName}» ({workbook.RowCount} строк).", workbook.FileName, workbook.Content, cancellationToken),
                DeliveryChannel.Bitrix24 => await bitrixService.SendFileAsync(target.Destination, reportName, workbook.FileName, workbook.Content, cancellationToken),
                _ => ChannelDeliveryResult.Failure("UNSUPPORTED_CHANNEL", $"Channel {target.Channel} is not supported.")
            };
        }
        catch (Exception ex)
        {
            logger.LogError("Unhandled delivery error ({ExceptionType}) for RunId={RunId}, Recipient={RecipientId}, Channel={Channel}", ex.GetType().Name, runId, target.RecipientId, target.Channel);
            result = ChannelDeliveryResult.Failure("UNHANDLED_EXCEPTION", ex.GetType().Name);
        }

        if (!result.IsSuccess)
            logger.LogWarning("Delivery failed for RunId={RunId}, Recipient={RecipientId}, Channel={Channel}, Destination={Destination}, ErrorCode={ErrorCode}, Error={Error}",
                runId, target.RecipientId, target.Channel, target.Destination, result.ErrorCode, result.ErrorMessage);

        attempt.Status = result.IsSuccess ? DeliveryAttemptStatus.Accepted : DeliveryAttemptStatus.Failed;
        attempt.ExternalMessageId = result.ExternalMessageId;
        attempt.ErrorCode = result.ErrorCode;
        attempt.ErrorMessage = result.ErrorMessage;
        return attempt;
    }

    private static (DeliveryRunStatus Status, int HttpStatus) ResolveRunOutcome(DeliveryRun run) =>
        run.FailedCount == 0 && run.SucceededCount == 0 && run.SkippedCount > 0 ? (DeliveryRunStatus.DuplicateSkipped, 200) :
        run.FailedCount == 0 ? (DeliveryRunStatus.Succeeded, 200) :
        run.SucceededCount > 0 || run.SkippedCount > 0 ? (DeliveryRunStatus.PartialFailure, 207) :
        (DeliveryRunStatus.Failed, 502);

    private static string SanitizeSingleLine(string value) => new(value.Trim().Where(ch => !char.IsControl(ch)).ToArray());

    private static string ComputePayloadHash(string reportName, byte[] csvBytes) =>
        Convert.ToHexString(SHA256.HashData([.. Encoding.UTF8.GetBytes($"{reportName}\n"), .. csvBytes])).ToLowerInvariant();
}
