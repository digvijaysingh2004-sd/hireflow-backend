using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Infrastructure.Security;

public static class ClientIp
{
    /// <summary>
    /// Returns the caller's IP address. X-Forwarded-For is ignored because callers can set it themselves.
    /// ClientIp:TrustedHeader names a header that the hosting proxy always overwrites (CF-Connecting-IP on Render).
    /// Leave it empty when the service is not behind such a proxy.
    /// </summary>
    public static IPAddress? Get(HttpContext context)
    {
        var header = context.RequestServices.GetRequiredService<IConfiguration>()["ClientIp:TrustedHeader"];
        if (!string.IsNullOrWhiteSpace(header)
            && context.Request.Headers.TryGetValue(header, out var values)
            && IPAddress.TryParse(values.ToString().Trim(), out var forwarded))
        {
            return forwarded;
        }

        return context.Connection.RemoteIpAddress;
    }
}
