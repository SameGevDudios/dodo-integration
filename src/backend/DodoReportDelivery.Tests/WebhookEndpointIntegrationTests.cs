using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DodoReportDelivery.Application.DTOs;
using DodoReportDelivery.Mocks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DodoReportDelivery.Tests;

[Collection("EnvSerial")]
public sealed class WebhookEndpointIntegrationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string? _prevLog;
    private readonly string? _prevFail;

    public WebhookEndpointIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"dodo-api-tests-{Guid.NewGuid():N}");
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

    private WebApplicationFactory<Program> CreateFactory(bool requireApiKey = false, string? apiKey = null)
    {
        var dbName = $"TestDb_{Guid.NewGuid():N}";
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("DB_PROVIDER", "InMemory");
            builder.UseSetting("Database:InMemoryName", dbName);
            builder.UseSetting("Delivery:UseMocks", "true");
            builder.UseSetting("Delivery:RequireApiKeyForDiagnostics", requireApiKey ? "true" : "false");
            builder.UseSetting("Delivery:ApiKey", apiKey ?? "");
            builder.UseSetting("Bitrix24:WebhookBaseUrl", "https://bitrix.example.test/rest/1/super-secret-token");
        });
    }

    private static MultipartFormDataContent CreateSupersetForm(string reportName, string csvContent)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(reportName, Encoding.UTF8), "name");
        form.Add(new StringContent("""{"notification_format":"CSV"}""", Encoding.UTF8), "header");

        var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes(csvContent));
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        form.Add(fileContent, "files", "report.csv");
        return form;
    }

    [Fact]
    public async Task PostWebhook_NominalAndPartialFailureAndRetry_WorkEndToEnd()
    {
        var logPath = Path.Combine(_tempDir, "integration.jsonl");
        Environment.SetEnvironmentVariable(DeliveryMockJournal.LogPathEnvVar, logPath);
        Environment.SetEnvironmentVariable(DeliveryMockJournal.FailChannelEnvVar, null);

        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        const string csv = "Точка,Выручка,Комментарий\n\"Точка, север\",12500.50,\"Повторный заказ\"\nЮг,9800.00,\n";

        // 1. Nominal run for Отчёт 1 -> 200 OK
        using (var form = CreateSupersetForm("Отчёт 1", csv))
        using (var response = await client.PostAsync("/webhook", form))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var detail = await response.Content.ReadFromJsonAsync<DeliveryRunDetailDto>();
            Assert.NotNull(detail);
            Assert.Equal("Succeeded", detail!.Status);
            Assert.Equal(4, detail.SucceededCount);
            Assert.Equal(0, detail.FailedCount);
        }

        // 2. Partial failure (SMTP fails, Bitrix24 succeeds) for Отчёт 3 with a fresh CSV -> 207 Multi-Status
        Environment.SetEnvironmentVariable(DeliveryMockJournal.FailChannelEnvVar, "email");
        const string csv2 = "Точка,Выручка,Комментарий\nЗапад,5000.00,Тест\n";
        Guid partialRunId;
        using (var form = CreateSupersetForm("Отчёт 3", csv2))
        using (var response = await client.PostAsync("/webhook", form))
        {
            Assert.Equal((HttpStatusCode)207, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("super-secret-token", raw, StringComparison.Ordinal);

            var detail = JsonSerializer.Deserialize<DeliveryRunDetailDto>(raw, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.NotNull(detail);
            partialRunId = detail!.Id;
            Assert.Equal("PartialFailure", detail.Status);
            Assert.Equal(2, detail.SucceededCount);
            Assert.Equal(2, detail.FailedCount);
        }

        // 3. Diagnostics endpoint shows failed email attempts and accepted Bitrix24 attempts
        using (var diagResponse = await client.GetAsync($"/api/v1/deliveries/{partialRunId}"))
        {
            Assert.Equal(HttpStatusCode.OK, diagResponse.StatusCode);
            var diag = await diagResponse.Content.ReadFromJsonAsync<DeliveryRunDetailDto>();
            Assert.NotNull(diag);
            Assert.Equal(2, diag!.Attempts.Count(a => a.Channel == "Email" && a.Status == "Failed" && a.ErrorCode == "451"));
            Assert.Equal(2, diag.Attempts.Count(a => a.Channel == "Bitrix24" && a.Status == "Accepted"));
        }

        // 4. Retry after SMTP recovers: skips already accepted Bitrix24, delivers only Email -> 200 OK
        Environment.SetEnvironmentVariable(DeliveryMockJournal.FailChannelEnvVar, null);
        using (var form = CreateSupersetForm("Отчёт 3", csv2))
        using (var retryResponse = await client.PostAsync("/webhook", form))
        {
            Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
            var detail = await retryResponse.Content.ReadFromJsonAsync<DeliveryRunDetailDto>();
            Assert.NotNull(detail);
            Assert.Equal("Succeeded", detail!.Status);
            Assert.Equal(2, detail.SucceededCount);
            Assert.Equal(2, detail.SkippedCount);
            Assert.Equal(0, detail.FailedCount);
        }
    }

    [Fact]
    public async Task Diagnostics_WhenApiKeyRequired_EnforcesHeaderAndHealthWorks()
    {
        using var factory = CreateFactory(requireApiKey: true, apiKey: "diag-secret-key");
        using var client = factory.CreateClient();

        using var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        using var unauth = await client.GetAsync("/api/v1/deliveries");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/deliveries");
        req.Headers.Add("X-Api-Key", "diag-secret-key");
        using var authed = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, authed.StatusCode);
    }

    [Fact]
    public async Task PostWebhook_NeverLogsBitrixSecretInHttpClientOrAppLogs()
    {
        var logPath = Path.Combine(_tempDir, "secret-audit.jsonl");
        Environment.SetEnvironmentVariable(DeliveryMockJournal.LogPathEnvVar, logPath);
        Environment.SetEnvironmentVariable(DeliveryMockJournal.FailChannelEnvVar, null);

        var logMessages = new ConcurrentQueue<string>();
        var dbName = $"TestDb_{Guid.NewGuid():N}";
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("DB_PROVIDER", "InMemory");
            builder.UseSetting("Database:InMemoryName", dbName);
            builder.UseSetting("Delivery:UseMocks", "true");
            builder.UseSetting("Bitrix24:WebhookBaseUrl", "https://bitrix.example.test/rest/1/super-secret-token");
            builder.ConfigureLogging(logging =>
            {
                logging.SetMinimumLevel(LogLevel.Trace);
                logging.AddProvider(new CapturingLoggerProvider(logMessages));
            });
        });

        using var client = factory.CreateClient();
        using var form = CreateSupersetForm("Отчёт 1", "Точка,Выручка\nЮг,9800.00\n");
        using var response = await client.PostAsync("/webhook", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(logMessages, msg => msg.Contains("super-secret-token", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(logMessages, msg => msg.Contains("bitrix.example.test", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Webhook_WhenAuthRequired_EnforcesSecret_AndSwaggerDisabledInProduction()
    {
        var dbName = $"TestDb_{Guid.NewGuid():N}";
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("DB_PROVIDER", "InMemory");
            builder.UseSetting("Database:InMemoryName", dbName);
            builder.UseSetting("Delivery:UseMocks", "true");
            builder.UseSetting("Delivery:RequireWebhookAuth", "true");
            builder.UseSetting("Delivery:WebhookSecret", "webhook-top-secret");
        });

        using var client = factory.CreateClient();

        using var swagger = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.NotFound, swagger.StatusCode);

        using var form1 = CreateSupersetForm("Отчёт 1", "Точка,Выручка\nЮг,9800.00\n");
        using var unauth = await client.PostAsync("/webhook", form1);
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        using var form2 = CreateSupersetForm("Отчёт 1", "Точка,Выручка\nЮг,9800.00\n");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/webhook") { Content = form2 };
        req.Headers.Add("X-Webhook-Secret", "webhook-top-secret");
        using var authed = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, authed.StatusCode);
    }

    private sealed class CapturingLoggerProvider(ConcurrentQueue<string> messages) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, messages);
        public void Dispose() { }

        private sealed class CapturingLogger(string categoryName, ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                messages.Enqueue($"[{categoryName}] {formatter(state, exception)} {exception?.Message}");
            }
        }
    }
}
