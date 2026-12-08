using System.Net.Mail;

namespace DodoReportDelivery.Mocks;

/// <summary>
/// Local SMTP substitute that simulates a 100 ms delivery delay, writes to the JSONL journal,
/// and raises an SMTP 451 exception when <c>DELIVERY_MOCK_FAIL=email</c>.
/// </summary>
public sealed class DeliveryMockSmtpClient
{
    public const string ChannelName = "email";
    public const SmtpStatusCode SimulatedFailureCode = (SmtpStatusCode)451;

    public string Host { get; }
    public int Port { get; }

    public DeliveryMockSmtpClient(string host = "smtp.example.test", int port = 25)
    {
        Host = host;
        Port = port;
    }

    public void SendMail(MailMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (DeliveryMockJournal.Attempt(ChannelName))
        {
            throw new SmtpException(SimulatedFailureCode, "Simulated SMTP failure");
        }
    }

    public void SendMail(string from, IEnumerable<string> recipients, string? subject = null, byte[]? body = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        ArgumentNullException.ThrowIfNull(recipients);
        _ = subject;
        _ = body;

        if (DeliveryMockJournal.Attempt(ChannelName))
        {
            throw new SmtpException(SimulatedFailureCode, "Simulated SMTP failure");
        }
    }

    public async Task SendMailAsync(MailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (await DeliveryMockJournal.AttemptAsync(ChannelName, cancellationToken).ConfigureAwait(false))
        {
            throw new SmtpException(SimulatedFailureCode, "Simulated SMTP failure");
        }
    }

    public async Task SendMailAsync(
        string from,
        IEnumerable<string> recipients,
        string? subject = null,
        byte[]? body = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        ArgumentNullException.ThrowIfNull(recipients);
        _ = subject;
        _ = body;

        if (await DeliveryMockJournal.AttemptAsync(ChannelName, cancellationToken).ConfigureAwait(false))
        {
            throw new SmtpException(SimulatedFailureCode, "Simulated SMTP failure");
        }
    }
}
