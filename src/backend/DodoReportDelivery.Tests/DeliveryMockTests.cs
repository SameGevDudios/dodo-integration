using System.Diagnostics;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using DodoReportDelivery.Mocks;

namespace DodoReportDelivery.Tests;

[CollectionDefinition("EnvSerial", DisableParallelization = true)]
public sealed class EnvSerialCollection;

[Collection("EnvSerial")]
public sealed class DeliveryMockTests : IDisposable
{
    private const string WebhookUrl = "https://bitrix.example.test/rest/1/sample-secret/im.v2.File.upload";
    private const string WebhookPayload = """{"dialogId":"101","fields":{"content":"c2FtcGxlIHJlcG9ydA=="}}""";

    private readonly string _tempDir;
    private readonly string? _prevLog;
    private readonly string? _prevFail;

    public DeliveryMockTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"dodo-mock-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _prevLog = Environment.GetEnvironmentVariable(DeliveryMockJournal.LogPathEnvVar);
        _prevFail = Environment.GetEnvironmentVariable(DeliveryMockJournal.FailChannelEnvVar);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(DeliveryMockJournal.LogPathEnvVar, _prevLog);
        Environment.SetEnvironmentVariable(DeliveryMockJournal.FailChannelEnvVar, _prevFail);
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private string ConfigureJournal(string? failChannel = null)
    {
        var path = Path.Combine(_tempDir, "delivery.jsonl");
        Environment.SetEnvironmentVariable(DeliveryMockJournal.LogPathEnvVar, path);
        Environment.SetEnvironmentVariable(DeliveryMockJournal.FailChannelEnvVar, failChannel);
        return path;
    }

    private static void AssertJournal(string path, params (string Channel, string Outcome)[] expected)
    {
        Assert.True(File.Exists(path), $"Expected journal file at {path}");
        var lines = File.ReadAllLines(path, Encoding.UTF8)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToArray();

        Assert.Equal(expected.Length, lines.Length);

        for (var i = 0; i < lines.Length; i++)
        {
            var entry = JsonSerializer.Deserialize<Dictionary<string, string>>(lines[i]);
            Assert.NotNull(entry);
            Assert.Equal(3, entry!.Count);
            Assert.False(string.IsNullOrWhiteSpace(entry["timestamp"]));
            Assert.Equal(expected[i].Channel, entry["channel"]);
            Assert.Equal(expected[i].Outcome, entry["outcome"]);
        }
    }

    [Fact]
    public async Task SendMailAsync_WaitsDelayAndRecordsAcceptedEntry()
    {
        var journal = ConfigureJournal();
        var smtp = new DeliveryMockSmtpClient();

        var sw = Stopwatch.StartNew();
        await smtp.SendMailAsync("reports@example.test", ["user1@example.test"], "Отчёт 1", "sample"u8.ToArray());
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds >= 85, $"Expected ~100ms delay, got {sw.ElapsedMilliseconds}ms");
        AssertJournal(journal, ("email", "accepted"));
    }

    [Fact]
    public void SendMail_Sync_RecordsAcceptedEntry()
    {
        var journal = ConfigureJournal();
        var smtp = new DeliveryMockSmtpClient();

        smtp.SendMail("reports@example.test", ["user1@example.test"]);

        AssertJournal(journal, ("email", "accepted"));
    }

    [Fact]
    public async Task SmtpFailure_Throws451AndLeavesWebhookAvailable()
    {
        var journal = ConfigureJournal("email");
        var smtp = new DeliveryMockSmtpClient();

        var ex = await Assert.ThrowsAsync<SmtpException>(() =>
            smtp.SendMailAsync("reports@example.test", ["user1@example.test"], "Отчёт 1"));
        Assert.Equal(DeliveryMockSmtpClient.SimulatedFailureCode, ex.StatusCode);

        using var http = new HttpClient(new DeliveryMockHttpMessageHandler());
        using var response = await http.PostAsync(
            WebhookUrl,
            new StringContent(WebhookPayload, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(701, doc.RootElement.GetProperty("result").GetProperty("messageId").GetInt32());

        AssertJournal(journal, ("email", "failed"), ("webhook", "accepted"));
    }

    [Fact]
    public async Task WebhookPost_Returns503JsonError_WhenWebhookFailureEnabled()
    {
        var journal = ConfigureJournal("webhook");
        using var client = new DeliveryMockWebhookClient();

        using var response = await client.PostAsync(
            WebhookUrl,
            new StringContent(WebhookPayload, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("MOCK_UNAVAILABLE", doc.RootElement.GetProperty("error").GetString());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error_description").GetString()));

        AssertJournal(journal, ("webhook", "failed"));
    }

    [Fact]
    public async Task JournalError_ReachesCaller_WhenDirectoryDoesNotExist()
    {
        ConfigureJournal();
        var missingPath = Path.Combine(_tempDir, "missing-subdir", "delivery.jsonl");
        Environment.SetEnvironmentVariable(DeliveryMockJournal.LogPathEnvVar, missingPath);

        using var client = new DeliveryMockWebhookClient();
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            client.PostAsync(WebhookUrl, new StringContent(WebhookPayload, Encoding.UTF8, "application/json")));
    }

    [Fact]
    public async Task ConcurrentWebhookCalls_ProduceValidJsonlLines()
    {
        var journal = ConfigureJournal();
        using var client = new DeliveryMockWebhookClient();

        var tasks = Enumerable.Range(0, 6)
            .Select(_ => client.PostAsync(WebhookUrl, new StringContent(WebhookPayload, Encoding.UTF8, "application/json")));

        var responses = await Task.WhenAll(tasks);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        var expected = Enumerable.Repeat(("webhook", "accepted"), 6).ToArray();
        AssertJournal(journal, expected);
    }
}
