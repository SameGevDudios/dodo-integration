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

        if (!IsAuthorized(context.HttpContext.Request, current.ApiKey, "X-Api-Key", "ApiKey"))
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

    internal static bool IsAuthorized(HttpRequest request, string expectedSecret, string headerName, string authScheme)
    {
        var provided = request.Headers[headerName].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(provided))
        {
            var auth = request.Headers.Authorization.FirstOrDefault();
            var prefix = $"{authScheme} ";
            if (!string.IsNullOrWhiteSpace(auth) && auth.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                provided = auth[prefix.Length..].Trim();
            }
        }

        return !string.IsNullOrWhiteSpace(provided) && FixedTimeEquals(provided, expectedSecret);
    }
}

public sealed class WebhookAuthFilter(IOptionsMonitor<DeliveryModeSettings> settings) : IAsyncActionFilter
{
    public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var current = settings.CurrentValue;
        if (!current.RequireWebhookAuth)
        {
            return next();
        }

        if (string.IsNullOrWhiteSpace(current.WebhookSecret))
        {
            context.Result = new ObjectResult(new { error = "Webhook authentication secret is not configured." }) { StatusCode = 500 };
            return Task.CompletedTask;
        }

        if (!ApiKeyAuthFilter.IsAuthorized(context.HttpContext.Request, current.WebhookSecret, "X-Webhook-Secret", "Bearer"))
        {
            context.Result = new UnauthorizedObjectResult(new { error = "Invalid or missing webhook secret." });
            return Task.CompletedTask;
        }

        return next();
    }
}
