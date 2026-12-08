using System.Security.Cryptography;
using System.Text;
using DodoReportDelivery.Application.Common.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace DodoReportDelivery.Api.Common;

public sealed class ApiKeyAuthFilter(IOptionsMonitor<DeliveryModeSettings> settings) : IAsyncActionFilter
{
    public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var current = settings.CurrentValue;
        if (!current.RequireApiKeyForDiagnostics)
        {
            return next();
        }

        if (string.IsNullOrWhiteSpace(current.ApiKey))
        {
            context.Result = new ObjectResult(new { error = "Diagnostics API key is not configured." }) { StatusCode = 500 };
            return Task.CompletedTask;
        }

        var provided = context.HttpContext.Request.Headers["X-Api-Key"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(provided))
        {
            var auth = context.HttpContext.Request.Headers.Authorization.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(auth) && auth.StartsWith("ApiKey ", StringComparison.OrdinalIgnoreCase))
            {
                provided = auth["ApiKey ".Length..].Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(provided) || !FixedTimeEquals(provided, current.ApiKey))
        {
            context.Result = new UnauthorizedObjectResult(new { error = "Invalid or missing API key." });
            return Task.CompletedTask;
        }

        return next();
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }
}
