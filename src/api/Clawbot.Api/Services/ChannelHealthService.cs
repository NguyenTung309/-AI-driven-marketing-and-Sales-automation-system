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
        var disconnected = await _db.Inboxes.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(i => i.IsActive && i.DeletedAt == null && i.ConnectionStatus == "disconnected", ct)
            .ConfigureAwait(false);
        var tokenOk = (_webhook.Token?.Length ?? 0) >= PancakeWebhookOptions.MinTokenLength;

        var checks = new[]
        {
            Check("config", configuredCount > 0, $"{configuredCount} active tenant config(s)"),
            Check("outbound", outboundCount > 0, $"{outboundCount}/{configuredCount} active config(s) have access token"),
            Check("webhook", tokenOk, tokenOk ? "webhook token configured" : "Pancake:Webhook:Token missing or shorter than 32 characters"),
            Check("connection", disconnected == 0, $"{disconnected} inbox(es) reported disconnected by Pancake"),
        };

        var status = checks.All(c => c.Status == "ok") ? "ok" : "degraded";
        return new ChannelHealthReport("PancakeChannelAdapter", status, configs.Count, configuredCount, checks);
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
