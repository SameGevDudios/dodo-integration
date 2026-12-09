using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DodoReportDelivery.Application.Common.Interfaces;
using DodoReportDelivery.Application.Common.Models;
using Microsoft.Extensions.Options;

namespace DodoReportDelivery.Infrastructure.Delivery;

public sealed partial class BitrixDeliveryService(
    IHttpClientFactory httpClientFactory,
    IOptions<BitrixSettings> bitrixOptions) : IBitrixDeliveryService
{
    public const string HttpClientName = "Bitrix24";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task<ChannelDeliveryResult> SendFileAsync(
        string dialogId,
        string message,
        string fileName,
        byte[] fileBytes,
        CancellationToken cancellationToken = default)
    {
        var baseUrl = bitrixOptions.Value.WebhookBaseUrl?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return ChannelDeliveryResult.Failure("BITRIX_CONFIG_MISSING", "Bitrix24 webhook URL is not configured.");
        }

        var endpoint = $"{baseUrl}/im.v2.File.upload";
        var payload = new BitrixUploadRequest(
            dialogId,
            new BitrixUploadFields(
                fileName,
                Convert.ToBase64String(fileBytes),
                message));

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.PostAsJsonAsync(endpoint, payload, JsonOptions, cancellationToken);
            var rawBody = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var (errorCode, errorDesc) = TryExtractBitrixError(rawBody);
                return ChannelDeliveryResult.Failure(
                    errorCode ?? ((int)response.StatusCode).ToString(),
                    RedactSecret(errorDesc, baseUrl) ?? $"Bitrix24 returned HTTP {(int)response.StatusCode}");
            }

            var messageId = TryExtractMessageId(rawBody);
            return ChannelDeliveryResult.Success(messageId);
        }
        catch (Exception ex)
        {
            // Never surface endpoint URL in error message since it contains the webhook secret.
            return ChannelDeliveryResult.Failure("BITRIX_REQUEST_ERROR", ex.GetType().Name);
        }
    }

    private static string? TryExtractMessageId(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("result", out var result)
                && result.TryGetProperty("messageId", out var msgId))
            {
                return msgId.ToString();
            }
        }
        catch (JsonException) { }

        return null;
    }

    private static (string? ErrorCode, string? Description) TryExtractBitrixError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var code = root.TryGetProperty("error", out var errEl) ? errEl.GetString() : null;
            var desc = root.TryGetProperty("error_description", out var descEl) ? descEl.GetString() : null;
            return (code, desc);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? RedactSecret(string? text, string baseUrl)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var redacted = text.Replace(baseUrl, "[REDACTED]", StringComparison.OrdinalIgnoreCase);
        return BitrixWebhookPathRegex().Replace(redacted, "/rest/$1/[REDACTED]");
    }

    [GeneratedRegex(@"/rest/(\d+)/[^/\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex BitrixWebhookPathRegex();

    private sealed record BitrixUploadRequest(
        [property: JsonPropertyName("dialogId")] string DialogId,
        [property: JsonPropertyName("fields")] BitrixUploadFields Fields);

    private sealed record BitrixUploadFields(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("content")] string Content,
        [property: JsonPropertyName("message")] string Message);
}
