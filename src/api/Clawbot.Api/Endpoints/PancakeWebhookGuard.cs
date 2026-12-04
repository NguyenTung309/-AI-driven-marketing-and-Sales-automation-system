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

        if (string.IsNullOrEmpty(options.Token) ||
            options.Token.Length < PancakeWebhookOptions.MinTokenLength ||
            string.IsNullOrEmpty(routeToken))
        {
            return false;
        }

        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(routeToken),
                Encoding.UTF8.GetBytes(options.Token)))
        {
            return false;
        }

        if (options.TrustedProxyCount < 0)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.AllowedIps))
        {
            return true;
        }

        var configured = options.AllowedIps.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (configured.Length == 0)
        {
            return false;
        }

        var allowed = new HashSet<IPAddress>(configured.Length);
        foreach (var entry in configured)
        {
            if (!IPAddress.TryParse(entry, out var parsed))
            {
                return false;
            }

            allowed.Add(Normalize(parsed));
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
            return ctx.Connection.RemoteIpAddress is { } remote ? Normalize(remote) : null;
        }

        var entries = ctx.Request.Headers["X-Forwarded-For"].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length < trustedProxyCount)
        {
            return null;
        }

        return IPAddress.TryParse(entries[entries.Length - trustedProxyCount], out var ip)
            ? Normalize(ip)
            : null;
    }

    private static IPAddress Normalize(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
}
