using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace BuildingBlocks.Infrastructure.Security;

/// <summary>
/// Resolves the key that signs and validates access tokens. Outside Development a private Jwt:SigningKey is
/// required, because anyone who knows the key can forge an admin token.
/// </summary>
public static class JwtSigningKey
{
    private const int MinimumBytes = 32;

    // Start of the key that used to be committed to this repository, so it must never be trusted again
    private const string PublishedKeyPrefix = "hireflow_super_secret";

    public static SymmetricSecurityKey Resolve(IConfiguration configuration, IHostEnvironment environment)
    {
        var configured = configuration["Jwt:SigningKey"]?.Trim();

        if (environment.IsDevelopment())
        {
            // All services derive the same local key, so no shared setup is needed
            return new SymmetricSecurityKey(string.IsNullOrEmpty(configured)
                ? SHA256.HashData(Encoding.UTF8.GetBytes("HireFlow local development"))
                : Encoding.UTF8.GetBytes(configured));
        }

        if (string.IsNullOrEmpty(configured)
            || configured.StartsWith(PublishedKeyPrefix, StringComparison.OrdinalIgnoreCase)
            || Encoding.UTF8.GetByteCount(configured) < MinimumBytes)
        {
            throw new InvalidOperationException(
                $"Jwt:SigningKey must be set to a private random value of at least {MinimumBytes} bytes outside Development. " +
                "Use the same value for the Identity, Hiring and Notification services (environment variable Jwt__SigningKey).");
        }

        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configured));
    }
}
