using DodoReportDelivery.Api.Common;
using DodoReportDelivery.Application.Features.Webhooks.Commands.ProcessSupersetWebhook;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace DodoReportDelivery.Api.Controllers;

[Route("api/v1/webhooks")]
[ServiceFilter(typeof(WebhookAuthFilter))]
public sealed class WebhookController(ISender sender) : ApiControllerBase
{
    [HttpPost("/webhook")]
    [HttpPost("superset")]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status207MultiStatus)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> ReceiveSupersetReport(
        [FromForm(Name = "name")] string? name,
        [FromForm(Name = "files")] List<IFormFile>? files,
        [FromForm(Name = "header")] string? header,
        [FromForm(Name = "text")] string? text,
        [FromForm(Name = "description")] string? description,
        [FromForm(Name = "url")] string? url,
        CancellationToken cancellationToken)
    {
        _ = text;
        _ = description;
        _ = url;

        if (string.IsNullOrWhiteSpace(name))
        {
            return BadRequest(new { error = "Form field 'name' is required." });
        }

        if (files is null || files.Count == 0)
        {
            return BadRequest(new { error = "Form file field 'files' is required." });
        }

        if (files.Count > 1)
        {
            return BadRequest(new { error = "Only one CSV attachment per webhook request is supported." });
        }

        var file = files[0];
        if (file.Length == 0)
        {
            return BadRequest(new { error = "Attached CSV file cannot be empty." });
        }

        await using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);

        var command = new ProcessSupersetWebhookCommand(
            name,
            buffer.ToArray(),
            string.IsNullOrWhiteSpace(file.FileName) ? "report.csv" : file.FileName,
            header);

        var result = await sender.Send(command, cancellationToken);
        return HandleResult(result);
    }
}
