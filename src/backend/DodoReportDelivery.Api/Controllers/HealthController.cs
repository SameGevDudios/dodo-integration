using DodoReportDelivery.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace DodoReportDelivery.Api.Controllers;

[ApiController]
[Route("health")]
public sealed class HealthController(AppDbContext dbContext) : ControllerBase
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
            timestampUtc = DateTimeOffset.UtcNow
        };

        return dbConnected ? Ok(payload) : StatusCode(StatusCodes.Status503ServiceUnavailable, payload);
    }
}
