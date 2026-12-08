using DodoReportDelivery.Application.Common.Models;
using Microsoft.AspNetCore.Mvc;

namespace DodoReportDelivery.Api.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
public abstract class ApiControllerBase : ControllerBase
{
    protected IActionResult HandleResult<T>(Result<T> result)
    {
        if (!result.IsSuccess)
        {
            return result.StatusCode switch
            {
                400 => BadRequest(new { error = result.Error }),
                401 => Unauthorized(new { error = result.Error }),
                403 => Forbid(),
                404 => NotFound(new { error = result.Error }),
                409 => Conflict(new { error = result.Error }),
                _ => StatusCode(result.StatusCode, new { error = result.Error ?? "An unexpected error occurred." })
            };
        }

        if (result.StatusCode == StatusCodes.Status204NoContent || result.Value is null)
        {
            return NoContent();
        }

        return StatusCode(result.StatusCode, result.Value);
    }
}
