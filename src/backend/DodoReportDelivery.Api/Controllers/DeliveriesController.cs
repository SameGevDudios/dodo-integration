using DodoReportDelivery.Api.Common;
using DodoReportDelivery.Application.Features.Deliveries.Queries.GetDeliveryRunById;
using DodoReportDelivery.Application.Features.Deliveries.Queries.GetDeliveryRuns;
using DodoReportDelivery.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace DodoReportDelivery.Api.Controllers;

[ServiceFilter(typeof(ApiKeyAuthFilter))]
public sealed class DeliveriesController(ISender sender) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetDeliveries(
        [FromQuery(Name = "report_name")] string? reportName,
        [FromQuery(Name = "status")] DeliveryRunStatus? status,
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        if (offset < 0 || limit is < 1 or > 100)
        {
            return BadRequest(new { error = "Query parameters must satisfy offset >= 0 and 1 <= limit <= 100." });
        }

        var result = await sender.Send(new GetDeliveryRunsQuery(reportName, status, offset, limit), cancellationToken);
        return HandleResult(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetDeliveryById(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetDeliveryRunByIdQuery(id), cancellationToken);
        return HandleResult(result);
    }
}
