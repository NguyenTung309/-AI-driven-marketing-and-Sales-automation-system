using Clawbot.Infrastructure.Persistence;
using Clawbot.SharedKernel.Channels;
using Clawbot.SharedKernel.Time;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clawbot.Infrastructure.Channels.Pancake;

public interface IPancakeWebhookHandler
{
    Task HandleAsync(string rawBody, CancellationToken ct);
}

// Một URL cho mọi tài khoản Pancake: định tuyến theo page_id tới MỌI Inbox active khớp (có thể nhiều tenant).
// Pancake ingress publishes directly via IBus to RabbitMQ; existing consumer persists messages.
public sealed partial class PancakeWebhookHandler(
    AppDbContext db,
    IBus publisher,
    IClock clock,
    ILogger<PancakeWebhookHandler> logger) : IPancakeWebhookHandler
{
    private sealed record Target(Guid InboxId, Guid TenantId, string Platform);

    internal static readonly TimeSpan DbBudget = TimeSpan.FromSeconds(8);

    public async Task HandleAsync(string rawBody, CancellationToken ct)
    {
        var envelope = PancakeWebhookParser.ParseEnvelope(rawBody, logger);
        if (envelope is null)
        {
            LogUnparseable(logger);
            return;
        }

        if (envelope.EventType is not ("messaging" or "connect_status") || string.IsNullOrEmpty(envelope.PageId))
        {
            LogIgnored(logger, envelope.EventType);
            return;
        }

        // The endpoint passes no request token, so bound DB work here: a hung SQL Server must not hold the
        // Pancake request open until nginx times out (vendor timeouts count toward webhook auto-disable).
        // Separate from the 5-second publish budget.
        using var dbTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        dbTimeout.CancelAfter(DbBudget);
        List<Target> targets;
        try
        {
            targets = await db.Inboxes
                .IgnoreQueryFilters()
                .Where(i => i.ExternalPageId == envelope.PageId && i.IsActive && i.DeletedAt == null)
                .Select(i => new Target(i.Id, i.TenantId, i.Platform))
                .ToListAsync(dbTimeout.Token)
                .ConfigureAwait(false);
            if (targets.Count == 0)
            {
                LogUnknownPage(logger, envelope.PageId, envelope.EventType);
                return;
            }

            if (envelope.EventType == "connect_status")
            {
                ApplyConnectStatus(envelope, await LoadInboxesAsync(targets, dbTimeout.Token).ConfigureAwait(false));
                await db.SaveChangesAsync(dbTimeout.Token).ConfigureAwait(false);
                return;
            }
        }
        catch (OperationCanceledException) when (dbTimeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            LogDbTimeout(logger, envelope.EventType, DbBudget.TotalSeconds);
            return;
        }

        if (envelope.Message is { } message)
        {
            await PublishPerTenantAsync(message, targets, ct).ConfigureAwait(false);
        }
    }

    private async Task PublishPerTenantAsync(ChannelMessage message, IReadOnlyList<Target> targets, CancellationToken ct)
    {
        using var publishTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        publishTimeout.CancelAfter(TimeSpan.FromSeconds(5));
        foreach (var target in targets.GroupBy(t => t.TenantId).Select(g => g.First()))
        {
            // Platform lấy từ Inbox đã kết nối, không đoán từ prefix page id → ingestor luôn khớp đúng inbox.
            try
            {
                await publisher.Publish(
                    new ChannelInboundMessageReceived(target.TenantId, message with { Channel = target.Platform }),
                    publishTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                if (logger.IsEnabled(LogLevel.Error))
                {
                    LogPublishFailed(logger, ex, target.TenantId, message.Metadata.GetValueOrDefault("external_message_id"));
                }
            }
        }
    }

    private async Task<List<Domain.Channels.Inbox>> LoadInboxesAsync(IReadOnlyList<Target> targets, CancellationToken ct)
    {
        var ids = targets.Select(t => t.InboxId).ToList();
        return await db.Inboxes.IgnoreQueryFilters().Where(i => ids.Contains(i.Id)).ToListAsync(ct).ConfigureAwait(false);
    }

    private void ApplyConnectStatus(PancakeWebhookEnvelope envelope, List<Domain.Channels.Inbox> inboxes)
    {
        if (envelope.ConnectStatus is not ("connected" or "disconnected"))
        {
            LogInvalidConnectStatus(logger, envelope.ConnectStatus);
            return;
        }

        var at = envelope.Timestamp ?? clock.UtcNow;
        foreach (var inbox in inboxes)
        {
            if (envelope.Timestamp is null && inbox.ConnectionStatusAt is not null)
            {
                continue;
            }

            if (inbox.ApplyConnectionStatus(envelope.ConnectStatus, at))
            {
                LogConnectionStatus(logger, inbox.Id, envelope.ConnectStatus);
            }
        }
    }

    [LoggerMessage(EventId = 9140, Level = LogLevel.Warning, Message = "Pancake webhook body could not be parsed")]
    private static partial void LogUnparseable(ILogger logger);

    [LoggerMessage(EventId = 9141, Level = LogLevel.Information, Message = "Pancake webhook event {EventType} ignored")]
    private static partial void LogIgnored(ILogger logger, string eventType);

    [LoggerMessage(EventId = 9142, Level = LogLevel.Warning,
        Message = "Pancake webhook from page {PageId} ({EventType}) has no active inbox; connect the page in ClawBot to receive it")]
    private static partial void LogUnknownPage(ILogger logger, string pageId, string eventType);

    [LoggerMessage(EventId = 9143, Level = LogLevel.Error,
        Message = "Pancake direct publish failed for tenant {TenantId}, message {ExternalMessageId}")]
    private static partial void LogPublishFailed(ILogger logger, Exception ex, Guid tenantId, string? externalMessageId);

    [LoggerMessage(EventId = 9144, Level = LogLevel.Information,
        Message = "Pancake webhook event connect_status:{ConnectStatus} ignored")]
    private static partial void LogInvalidConnectStatus(ILogger logger, string? connectStatus);

    [LoggerMessage(EventId = 9146, Level = LogLevel.Error,
        Message = "Pancake webhook {EventType} dropped: database work exceeded {BudgetSeconds}s budget")]
    private static partial void LogDbTimeout(ILogger logger, string eventType, double budgetSeconds);

    [LoggerMessage(EventId = 9145, Level = LogLevel.Information, Message = "Inbox {InboxId} connection status set to {Status}")]
    private static partial void LogConnectionStatus(ILogger logger, Guid inboxId, string status);
}
