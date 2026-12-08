using System.Net;
using System.Security.Cryptography;
using System.Text;
using Clawbot.Infrastructure.Channels.Pancake;

namespace Clawbot.Api.Endpoints;

public static class PancakeWebhookGuard
{
    public static bool IsAuthorized(string? routeToken, HttpContext ctx, PancakeWebhookOptions options)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(options);

        if (options.GetConfigurationError() is not null || string.IsNullOrEmpty(routeToken))
        {
            return false;
        }

        // Hash both sides so the constant-time compare does not leak the token length.
        if (!CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(routeToken)),
                SHA256.HashData(Encoding.UTF8.GetBytes(options.Token))))
        {
            return false;
        }

        options.TryGetAllowedIps(out var allowed);
        if (allowed is null)
        {
            return true;
        }

        var client = ResolveClientIp(ctx, options.TrustedProxyCount);
        return client is not null && allowed.Contains(client);
    }

    // nginx nối IP thật vào X-Forwarded-For, Gateway nối IP nginx: client = phần tử thứ (len - N).
    // Các phần tử bên trái do bên gửi tự đặt, không tin.
    public static IPAddress? ResolveClientIp(HttpContext ctx, int trustedProxyCount)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (trustedProxyCount < 0)
        {
            return null;
        }

        if (trustedProxyCount == 0)
        {
            return ctx.Connection.RemoteIpAddress is { } remote ? PancakeWebhookOptions.NormalizeIp(remote) : null;
        }

        var entries = ctx.Request.Headers["X-Forwarded-For"].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length < trustedProxyCount)
        {
            return null;
        }

        return IPAddress.TryParse(entries[entries.Length - trustedProxyCount], out var ip)
            ? PancakeWebhookOptions.NormalizeIp(ip)
            : null;
    }

}
