using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace DodoReportDelivery.Api;

internal static class AuthFilters
{
    public static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> RequireSecret(
        string header, string scheme, string label, Func<DeliveryModeSettings, (bool Required, string? Expected)> selector) =>
        async (ctx, next) =>
        {
            var (required, expected) = selector(ctx.HttpContext.RequestServices.GetRequiredService<IOptionsMonitor<DeliveryModeSettings>>().CurrentValue);
            if (!required) return await next(ctx);
            if (string.IsNullOrWhiteSpace(expected)) return Results.Json(new { error = $"{label} is not configured." }, statusCode: 500);

            var req = ctx.HttpContext.Request;
            var provided = req.Headers[header].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(provided))
            {
                var auth = req.Headers.Authorization.FirstOrDefault();
                if (auth is not null && auth.StartsWith($"{scheme} ", StringComparison.OrdinalIgnoreCase))
                    provided = auth[(scheme.Length + 1)..].Trim();
            }

            if (string.IsNullOrWhiteSpace(provided) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(expected)))
                return Results.Json(new { error = $"Invalid or missing {label.ToLowerInvariant()}." }, statusCode: 401);

            return await next(ctx);
        };
}
