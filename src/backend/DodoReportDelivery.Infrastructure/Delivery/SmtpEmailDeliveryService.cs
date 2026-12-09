using System.Net.Mail;
using DodoReportDelivery.Application.Common.Interfaces;
using DodoReportDelivery.Application.Common.Models;
using DodoReportDelivery.Mocks;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using MailKitSmtpClient = MailKit.Net.Smtp.SmtpClient;

namespace DodoReportDelivery.Infrastructure.Delivery;

public sealed class SmtpEmailDeliveryService(
    IOptions<SmtpSettings> smtpOptions,
    IOptions<DeliveryModeSettings> deliveryOptions) : IEmailDeliveryService
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public async Task<ChannelDeliveryResult> SendAsync(
        string toEmail,
        string subject,
        string bodyText,
        string attachmentFileName,
        byte[] attachmentBytes,
        CancellationToken cancellationToken = default)
    {
        var smtp = smtpOptions.Value;
        var message = BuildMimeMessage(smtp, toEmail, subject, bodyText, attachmentFileName, attachmentBytes);

        if (deliveryOptions.Value.UseMocks)
        {
            return await SendViaMockAsync(smtp, toEmail, subject, message, cancellationToken);
        }

        return await SendViaMailKitAsync(smtp, message, cancellationToken);
    }

    private static MimeMessage BuildMimeMessage(
        SmtpSettings smtp,
        string toEmail,
        string subject,
        string bodyText,
        string attachmentFileName,
        byte[] attachmentBytes)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(smtp.FromName, smtp.FromAddress));
        message.To.Add(MailboxAddress.Parse(toEmail));
        message.Subject = subject;

        var builder = new BodyBuilder { TextBody = bodyText };
        builder.Attachments.Add(attachmentFileName, attachmentBytes, ContentType.Parse(XlsxContentType));
        message.Body = builder.ToMessageBody();
        return message;
    }

    private static async Task<ChannelDeliveryResult> SendViaMockAsync(
        SmtpSettings smtp,
        string toEmail,
        string subject,
        MimeMessage message,
        CancellationToken cancellationToken)
    {
        try
        {
            using var serialized = new MemoryStream();
            await message.WriteToAsync(serialized, cancellationToken);

            var mockClient = new DeliveryMockSmtpClient(smtp.Host, smtp.Port);
            await mockClient.SendMailAsync(
                smtp.FromAddress,
                [toEmail],
                subject,
                serialized.ToArray(),
                cancellationToken);

            return ChannelDeliveryResult.Success($"mock-smtp:{message.MessageId}");
        }
        catch (SmtpException ex)
        {
            return ChannelDeliveryResult.Failure(((int)ex.StatusCode).ToString(), ex.Message);
        }
        catch (Exception ex)
        {
            return ChannelDeliveryResult.Failure("SMTP_MOCK_ERROR", ex.Message);
        }
    }

    private static async Task<ChannelDeliveryResult> SendViaMailKitAsync(
        SmtpSettings smtp,
        MimeMessage message,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = new MailKitSmtpClient();
            var socketOptions = smtp.UseSsl
                ? (smtp.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls)
                : SecureSocketOptions.None;
            await client.ConnectAsync(smtp.Host, smtp.Port, socketOptions, cancellationToken);

            if (!string.IsNullOrWhiteSpace(smtp.Username))
            {
                await client.AuthenticateAsync(smtp.Username, smtp.Password ?? string.Empty, cancellationToken);
            }

            var response = await client.SendAsync(message, cancellationToken);
            await client.DisconnectAsync(quit: true, cancellationToken);
            return ChannelDeliveryResult.Success(string.IsNullOrWhiteSpace(response) ? message.MessageId : response);
        }
        catch (Exception ex)
        {
            return ChannelDeliveryResult.Failure("SMTP_ERROR", ex.Message);
        }
    }
}
