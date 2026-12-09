using DodoReportDelivery.Domain.Enums;

namespace DodoReportDelivery.Application.Common.Models;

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
