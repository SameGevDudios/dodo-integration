using DodoReportDelivery.Application.Common.Models;
using DodoReportDelivery.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace DodoReportDelivery.Api.Controllers;

[ApiController]
[Route("health")]
public sealed class HealthController(
    AppDbContext dbContext,
    IOptionsMonitor<DeliveryModeSettings> deliverySettings) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var dbConnected = await dbContext.Database.CanConnectAsync(cancellationToken);
        var status = dbConnected ? "healthy" : "degraded";
        var payload = new
        {
            status,
            database = dbConnected ? "connected" : "unreachable",
            deliveryMode = deliverySettings.CurrentValue.UseMocks ? "Mocks" : "Live",
            timestampUtc = DateTimeOffset.UtcNow
        };

        return dbConnected ? Ok(payload) : StatusCode(StatusCodes.Status503ServiceUnavailable, payload);
    }
}
