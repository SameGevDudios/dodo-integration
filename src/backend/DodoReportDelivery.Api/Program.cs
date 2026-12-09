using System.Text.Json.Serialization;
using DodoReportDelivery.Api.Common;
using DodoReportDelivery.Application;
using DodoReportDelivery.Infrastructure;
using DodoReportDelivery.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

// Map flat .env-style variables onto ASP.NET Core configuration keys.
var envOverrides = new Dictionary<string, string?>();
void MapEnv(string envName, string configKey)
{
    var val = Environment.GetEnvironmentVariable(envName);
    if (!string.IsNullOrWhiteSpace(val)) envOverrides[configKey] = val;
}
MapEnv("DELIVERY_USE_MOCKS", "Delivery:UseMocks");
MapEnv("DIAGNOSTICS_REQUIRE_API_KEY", "Delivery:RequireApiKeyForDiagnostics");
MapEnv("DIAGNOSTICS_API_KEY", "Delivery:ApiKey");
MapEnv("WEBHOOK_REQUIRE_AUTH", "Delivery:RequireWebhookAuth");
MapEnv("WEBHOOK_SECRET", "Delivery:WebhookSecret");
MapEnv("BITRIX24_WEBHOOK_URL", "Bitrix24:WebhookBaseUrl");
MapEnv("SMTP_HOST", "Smtp:Host");
MapEnv("SMTP_PORT", "Smtp:Port");
MapEnv("SMTP_USE_SSL", "Smtp:UseSsl");
MapEnv("SMTP_USERNAME", "Smtp:Username");
MapEnv("SMTP_PASSWORD", "Smtp:Password");
MapEnv("SMTP_FROM", "Smtp:FromAddress");
MapEnv("SMTP_FROM_NAME", "Smtp:FromName");
if (envOverrides.Count > 0)
{
    builder.Configuration.AddInMemoryCollection(envOverrides);
}

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 52_428_800; // 50 MB CSV upper bound
});

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<ApiKeyAuthFilter>();
builder.Services.AddScoped<WebhookAuthFilter>();

builder.Services.Configure<RouteOptions>(options =>
{
    options.LowercaseUrls = true;
    options.LowercaseQueryStrings = true;
});

builder.Services.AddControllers(options =>
{
    options.Conventions.Add(new RouteTokenTransformerConvention(new SnakeCaseParameterTransformer()));
})
.AddJsonOptions(options =>
{
    options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Dodo Report Delivery API",
        Version = "v1",
        Description = "Superset 6.1 CSV-to-XLSX report delivery service (SMTP & Bitrix24)."
    });

    c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Description = "Optional API Key for diagnostics endpoints. Header: \"X-Api-Key: {key}\"",
        Name = "X-Api-Key",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

app.Run();

public partial class Program;
