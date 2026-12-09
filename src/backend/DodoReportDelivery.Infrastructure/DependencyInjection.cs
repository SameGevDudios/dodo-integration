using DodoReportDelivery.Application.Common.Interfaces;
using DodoReportDelivery.Application.Common.Models;
using DodoReportDelivery.Domain.Repositories;
using DodoReportDelivery.Infrastructure.Conversion;
using DodoReportDelivery.Infrastructure.Delivery;
using DodoReportDelivery.Infrastructure.Persistence;
using DodoReportDelivery.Infrastructure.Repositories;
using DodoReportDelivery.Infrastructure.Routing;
using DodoReportDelivery.Mocks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DodoReportDelivery.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<ReportRoutingOptions>(configuration.GetSection(ReportRoutingOptions.SectionName));
        services.Configure<SmtpSettings>(configuration.GetSection(SmtpSettings.SectionName));
        services.Configure<BitrixSettings>(configuration.GetSection(BitrixSettings.SectionName));
        services.Configure<DeliveryModeSettings>(configuration.GetSection(DeliveryModeSettings.SectionName));

        services.AddDbContext<AppDbContext>((sp, options) =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var dbProvider = cfg["DB_PROVIDER"] ?? cfg["Database:Provider"] ?? "PostgreSQL";
            if (string.Equals(dbProvider, "InMemory", StringComparison.OrdinalIgnoreCase))
            {
                var dbName = cfg["Database:InMemoryName"] ?? "DodoReportDeliveryDb";
                options.UseInMemoryDatabase(dbName);
            }
            else
            {
                var connectionString = cfg.GetConnectionString("DefaultConnection")
                    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection must be configured when using PostgreSQL.");
                options.UseNpgsql(connectionString);
            }
        });

        services.AddScoped<IDeliveryRunRepository, DeliveryRunRepository>();
        services.AddSingleton<ICsvToXlsxConverter, CsvToXlsxConverter>();
        services.AddSingleton<IReportRoutingProvider, ConfigReportRoutingProvider>();
        services.AddScoped<IEmailDeliveryService, SmtpEmailDeliveryService>();
        services.AddScoped<IBitrixDeliveryService, BitrixDeliveryService>();

        var useMocks = configuration.GetValue<bool?>("Delivery:UseMocks") ?? true;
        var bitrixTimeout = configuration.GetValue<int?>("Bitrix24:TimeoutSeconds") ?? 30;

        var httpBuilder = services.AddHttpClient(BitrixDeliveryService.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(bitrixTimeout);
        });

        // Prevent HttpClientFactory from logging the Bitrix24 webhook URL (contains secret token).
        httpBuilder.RemoveAllLoggers();

        if (useMocks)
        {
            httpBuilder.ConfigurePrimaryHttpMessageHandler(() => new DeliveryMockHttpMessageHandler());
        }

        return services;
    }
}
