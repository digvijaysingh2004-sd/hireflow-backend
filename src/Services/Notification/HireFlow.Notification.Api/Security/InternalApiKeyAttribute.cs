using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HireFlow.Notification.Api.Security;

/// <summary>
/// Restricts an endpoint to other HireFlow services, which send the shared InternalApi:Key in a header.
/// If no key is configured the endpoint is open in Development and closed everywhere else.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class InternalApiKeyAttribute : Attribute, IAuthorizationFilter
{
    public const string HeaderName = "X-Internal-Api-Key";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var services = context.HttpContext.RequestServices;
        var expectedKey = services.GetRequiredService<IConfiguration>()["InternalApi:Key"];

        if (string.IsNullOrWhiteSpace(expectedKey))
        {
            if (services.GetRequiredService<IHostEnvironment>().IsDevelopment()) return;

            services.GetRequiredService<ILogger<InternalApiKeyAttribute>>()
                .LogError("InternalApi:Key is not configured, so internal endpoints are rejecting all requests.");
        }
        else if (context.HttpContext.Request.Headers.TryGetValue(HeaderName, out var providedKey)
            && CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(providedKey.ToString())),
                SHA256.HashData(Encoding.UTF8.GetBytes(expectedKey.Trim()))))
        {
            return;
        }

        context.Result = new UnauthorizedObjectResult(new { message = "A valid internal API key is required." });
    }
}
