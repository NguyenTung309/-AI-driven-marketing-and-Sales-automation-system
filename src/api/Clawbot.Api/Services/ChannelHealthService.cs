using Clawbot.Infrastructure.Channels.Pancake;
using Clawbot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Clawbot.Api.Services;

public sealed class ChannelHealthService(AppDbContext db, IOptions<PancakeWebhookOptions> webhookOptions)
{
    private readonly AppDbContext _db = db;
    private readonly PancakeWebhookOptions _webhook = webhookOptions.Value;

    public async Task<ChannelHealthReport> GetPancakeAsync(CancellationToken ct = default)
    {
        var configs = await _db.PancakeConfigs.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var active = configs.Where(c => c.IsActive).ToList();
        var configuredCount = active.Count;
        var outboundCount = active.Count(c => !string.IsNullOrEmpty(c.AccessTokenEncrypted));
        // Few rows (one per connected page): project and aggregate in memory (SQLite cannot MAX a DateTimeOffset).
        var inboxes = await _db.Inboxes.IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.IsActive && i.DeletedAt == null)
            .Select(i => new { i.ConnectionStatus, i.ConnectionStatusAt })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var webhookError = _webhook.GetConfigurationError();

        var checks = new[]
        {
            Check("config", configuredCount > 0, $"{configuredCount} active tenant config(s)"),
            Check("outbound", outboundCount > 0, $"{outboundCount}/{configuredCount} active config(s) have access token"),
            Check("webhook", webhookError is null, webhookError ?? "webhook token, allowed IPs and proxy count are valid"),
            ConnectionCheck(inboxes.Select(i => (i.ConnectionStatus, i.ConnectionStatusAt)).ToList()),
        };

        var status = checks.Any(c => c.Status == "degraded") ? "degraded"
            : checks.Any(c => c.Status == "unknown") ? "unknown"
            : "ok";
        return new ChannelHealthReport("PancakeChannelAdapter", status, configs.Count, configuredCount, checks);
    }

    // Spec §5.5: no connect_status yet is "unknown" (a valid token does not prove callbacks arrive);
    // show the time of the latest status and never infer "disconnected" from a quiet page.
    private static ChannelHealthCheck ConnectionCheck(List<(string? Status, DateTimeOffset? At)> inboxes)
    {
        var disconnected = inboxes.Count(i => i.Status == "disconnected");
        var unknown = inboxes.Count(i => i.Status is null);
        var lastAt = inboxes.Where(i => i.At is not null).Select(i => i.At!.Value).DefaultIfEmpty().Max();
        var last = lastAt == default ? "never" : lastAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var detail = $"{disconnected} disconnected, {unknown} without connect_status of {inboxes.Count} active inbox(es); last status at {last}";
        var status = disconnected > 0 ? "degraded" : unknown > 0 ? "unknown" : "ok";
        return new ChannelHealthCheck("connection", status, detail);
    }

    private static ChannelHealthCheck Check(string name, bool ok, string detail) =>
        new(name, ok ? "ok" : "degraded", detail);
}

public sealed record ChannelHealthReport(
    string Adapter,
    string Status,
    int TotalConfigs,
    int ConfiguredTenants,
    IReadOnlyList<ChannelHealthCheck> Checks);

public sealed record ChannelHealthCheck(string Name, string Status, string Detail);
