using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DodoReportDelivery.Mocks;

/// <summary>
/// Records simulated delivery attempts to a JSONL journal file with a 100 ms delay and disk fsync.
/// </summary>
public static class DeliveryMockJournal
{
    public const string LogPathEnvVar = "DELIVERY_MOCK_LOG";
    public const string FailChannelEnvVar = "DELIVERY_MOCK_FAIL";
    public const string DefaultLogFileName = "delivery-mock.jsonl";

    private static readonly TimeSpan SimulatedDelay = TimeSpan.FromMilliseconds(100);
    private static readonly object WriteGate = new();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static bool Attempt(string channel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        Thread.Sleep(SimulatedDelay);
        return RecordAttempt(channel);
    }

    public static async Task<bool> AttemptAsync(string channel, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        await Task.Delay(SimulatedDelay, cancellationToken).ConfigureAwait(false);
        return RecordAttempt(channel);
    }

    private static bool RecordAttempt(string channel)
    {
        var failChannel = Environment.GetEnvironmentVariable(FailChannelEnvVar);
        var failed = string.Equals(failChannel, channel, StringComparison.Ordinal);

        var entry = new JournalEntry(
            DateTime.UtcNow.ToString("O"),
            channel,
            failed ? "failed" : "accepted");

        var logPath = Environment.GetEnvironmentVariable(LogPathEnvVar);
        if (string.IsNullOrWhiteSpace(logPath))
        {
            logPath = DefaultLogFileName;
        }

        var jsonLine = JsonSerializer.Serialize(entry, JsonOptions) + "\n";
        var bytes = Utf8NoBom.GetBytes(jsonLine);

        lock (WriteGate)
        {
            using var stream = new FileStream(
                logPath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read);

            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }

        return failed;
    }

    private sealed record JournalEntry(
        [property: JsonPropertyName("timestamp")] string Timestamp,
        [property: JsonPropertyName("channel")] string Channel,
        [property: JsonPropertyName("outcome")] string Outcome);
}
