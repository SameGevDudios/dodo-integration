using System.Text.Json;
using System.Text.Json.Serialization;
using DodoReportDelivery.Api;
using DodoReportDelivery.Mocks;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

var envOverrides = new Dictionary<string, string?>();
foreach (var (env, key) in new[]
{
    ("DELIVERY_USE_MOCKS", "Delivery:UseMocks"), ("DIAGNOSTICS_REQUIRE_API_KEY", "Delivery:RequireApiKeyForDiagnostics"), ("DIAGNOSTICS_API_KEY", "Delivery:ApiKey"),
    ("WEBHOOK_REQUIRE_AUTH", "Delivery:RequireWebhookAuth"), ("WEBHOOK_SECRET", "Delivery:WebhookSecret"), ("BITRIX24_WEBHOOK_URL", "Bitrix24:WebhookBaseUrl"),
    ("SMTP_HOST", "Smtp:Host"), ("SMTP_PORT", "Smtp:Port"), ("SMTP_USE_SSL", "Smtp:UseSsl"), ("SMTP_USERNAME", "Smtp:Username"),
    ("SMTP_PASSWORD", "Smtp:Password"), ("SMTP_FROM", "Smtp:FromAddress"), ("SMTP_FROM_NAME", "Smtp:FromName")
})
    if (Environment.GetEnvironmentVariable(env) is { Length: > 0 } val && !string.IsNullOrWhiteSpace(val)) envOverrides[key] = val;
if (envOverrides.Count > 0) builder.Configuration.AddInMemoryCollection(envOverrides);

builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 52_428_800);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.Configure<ReportRoutingOptions>(builder.Configuration.GetSection(ReportRoutingOptions.SectionName));
builder.Services.Configure<SmtpSettings>(builder.Configuration.GetSection(SmtpSettings.SectionName));
builder.Services.Configure<BitrixSettings>(builder.Configuration.GetSection(BitrixSettings.SectionName));
builder.Services.Configure<DeliveryModeSettings>(builder.Configuration.GetSection(DeliveryModeSettings.SectionName));

builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var provider = cfg["DB_PROVIDER"] ?? cfg["Database:Provider"] ?? "PostgreSQL";
    if (string.Equals(provider, "InMemory", StringComparison.OrdinalIgnoreCase))
        options.UseInMemoryDatabase(cfg["Database:InMemoryName"] ?? "DodoReportDeliveryDb");
    else
        options.UseNpgsql(cfg.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection must be configured when using PostgreSQL."));
});

builder.Services.AddScoped<IDeliveryRunRepository, DeliveryRunRepository>();
builder.Services.AddSingleton<ICsvToXlsxConverter, CsvToXlsxConverter>();
builder.Services.AddSingleton<IReportRoutingProvider, ConfigReportRoutingProvider>();
builder.Services.AddScoped<IEmailDeliveryService, SmtpEmailDeliveryService>();
builder.Services.AddScoped<IBitrixDeliveryService, BitrixDeliveryService>();
builder.Services.AddScoped<ReportDeliveryService>();

var httpBuilder = builder.Services.AddHttpClient(BitrixDeliveryService.HttpClientName,
    c => c.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("Bitrix24:TimeoutSeconds") ?? 30));
httpBuilder.RemoveAllLoggers();
if (builder.Configuration.GetValue<bool?>("Delivery:UseMocks") ?? true)
    httpBuilder.ConfigurePrimaryHttpMessageHandler(() => new DeliveryMockHttpMessageHandler());

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "Dodo Report Delivery API", Version = "v1" });
    c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme { Name = "X-Api-Key", In = ParameterLocation.Header, Type = SecuritySchemeType.ApiKey });
});

var app = builder.Build();
using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();

if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }

app.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
{
    var connected = await db.Database.CanConnectAsync(ct);
    var payload = new { status = connected ? "healthy" : "degraded", database = connected ? "connected" : "unreachable", timestampUtc = DateTimeOffset.UtcNow };
    return connected ? Results.Ok(payload) : Results.Json(payload, statusCode: 503);
});

async Task<IResult> HandleWebhook(HttpRequest request, ReportDeliveryService service, CancellationToken ct)
{
    if (!request.HasFormContentType) return Results.BadRequest(new { error = "Expected multipart/form-data request." });
    var form = await request.ReadFormAsync(ct);
    var name = form["name"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "Form field 'name' is required." });

    var files = form.Files.GetFiles("files");
    if (files.Count == 0) return Results.BadRequest(new { error = "Form file field 'files' is required." });
    if (files.Count > 1) return Results.BadRequest(new { error = "Only one CSV attachment per webhook request is supported." });
    if (files[0].Length == 0) return Results.BadRequest(new { error = "Attached CSV file cannot be empty." });

    await using var buffer = new MemoryStream();
    await files[0].CopyToAsync(buffer, ct);
    var sourceName = string.IsNullOrWhiteSpace(files[0].FileName) ? "report.csv" : files[0].FileName;
    var (statusCode, detail, error) = await service.ProcessAsync(name, buffer.ToArray(), sourceName, ct);
    return error is not null ? Results.Json(new { error }, statusCode: statusCode) : Results.Json(detail, statusCode: statusCode);
}

app.MapPost("/webhook", HandleWebhook).AddEndpointFilter(AuthFilters.RequireSecret("X-Webhook-Secret", "Bearer", "Webhook authentication secret", s => (s.RequireWebhookAuth, s.WebhookSecret))).DisableAntiforgery();
app.MapPost("/api/v1/webhooks/superset", HandleWebhook).AddEndpointFilter(AuthFilters.RequireSecret("X-Webhook-Secret", "Bearer", "Webhook authentication secret", s => (s.RequireWebhookAuth, s.WebhookSecret))).DisableAntiforgery();

var deliveries = app.MapGroup("/api/v1/deliveries").AddEndpointFilter(AuthFilters.RequireSecret("X-Api-Key", "ApiKey", "Diagnostics API key", s => (s.RequireApiKeyForDiagnostics, s.ApiKey)));
deliveries.MapGet("/", async (IDeliveryRunRepository repo, string? report_name, DeliveryRunStatus? status, int offset = 0, int limit = 20, CancellationToken ct = default) =>
{
    if (offset < 0 || limit is < 1 or > 100)
        return Results.BadRequest(new { error = "Query parameters must satisfy offset >= 0 and 1 <= limit <= 100." });
    var (items, total) = await repo.GetPagedAsync(report_name, status, offset, limit, ct);
    return Results.Ok(new PagedResponse<DeliveryRunDetailDto>(items.Select(x => x.ToDto(includeAttempts: false)).ToList(), total, offset, limit));
});
deliveries.MapGet("/{id:guid}", async (Guid id, IDeliveryRunRepository repo, CancellationToken ct) =>
{
    var run = await repo.GetByIdWithAttemptsAsync(id, ct);
    return run is null ? Results.NotFound(new { error = $"Delivery run '{id}' was not found." }) : Results.Ok(run.ToDto());
});

app.Run();
public partial class Program;
