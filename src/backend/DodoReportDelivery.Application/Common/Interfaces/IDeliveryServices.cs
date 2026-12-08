using DodoReportDelivery.Domain.Enums;

namespace DodoReportDelivery.Application.Common.Interfaces;

public sealed record ConvertedWorkbook(string FileName, byte[] Content, int RowCount, int ColumnCount);

public sealed record ResolvedDeliveryTarget(
    string RecipientId,
    string? RecipientRole,
    DeliveryChannel Channel,
    string Destination);

public sealed record ChannelDeliveryResult(
    bool IsSuccess,
    string? ExternalMessageId = null,
    string? ErrorCode = null,
    string? ErrorMessage = null)
{
    public static ChannelDeliveryResult Success(string? externalMessageId = null) =>
        new(true, externalMessageId);

    public static ChannelDeliveryResult Failure(string? errorCode, string? errorMessage) =>
        new(false, null, errorCode, errorMessage);
}

public interface ICsvToXlsxConverter
{
    ConvertedWorkbook Convert(byte[] csvBytes, string? sourceFileName);
}

public interface IReportRoutingProvider
{
    IReadOnlyList<ResolvedDeliveryTarget>? GetTargets(string reportName);
}

public interface IEmailDeliveryService
{
    Task<ChannelDeliveryResult> SendAsync(
        string toEmail,
        string subject,
        string bodyText,
        string attachmentFileName,
        byte[] attachmentBytes,
        CancellationToken cancellationToken = default);
}

public interface IBitrixDeliveryService
{
    Task<ChannelDeliveryResult> SendFileAsync(
        string dialogId,
        string message,
        string fileName,
        byte[] fileBytes,
        CancellationToken cancellationToken = default);
}
