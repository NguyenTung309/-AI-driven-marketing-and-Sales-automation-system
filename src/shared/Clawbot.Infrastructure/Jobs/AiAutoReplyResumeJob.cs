using Clawbot.Infrastructure.Messaging;
using Clawbot.Infrastructure.Persistence;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clawbot.Infrastructure.Jobs;

// Sale gửi tay -> AI tạm nhường, đặt AiAutoReplyResumeAt. Consumer chỉ bật lại khi khách NHẮN TIẾP;
// job này lo case khách im luôn: hết cửa sổ nhường thì tự bật lại AI và trả lời tin khách đang treo.
// Scope job không có tenant -> IgnoreQueryFilters + truyền tenantId tường minh (xem hangfire-job-scope-has-no-tenant).
public sealed partial class AiAutoReplyResumeJob(
    AppDbContext db,
    IAiAutoReplyResumer resumer,
    ILogger<AiAutoReplyResumeJob> logger)
{
    private const int BatchLimit = 50;

    // Age windows (since the conversation's last message) in which the every-minute sweep may recover a
    // hanging customer message. Each 2-minute window gives at most ~2 attempts; nothing older than 17 min.
    internal static readonly (TimeSpan From, TimeSpan To)[] RecoveryWindows =
    [
        (TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3)),
        (TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(7)),
        (TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(17)),
    ];

    private readonly AppDbContext _db = db;
    private readonly IAiAutoReplyResumer _resumer = resumer;
    private readonly ILogger<AiAutoReplyResumeJob> _logger = logger;

    [DisableConcurrentExecution(timeoutInSeconds: 120)]
    public async Task RunAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;

        var due = await _db.Conversations
            .IgnoreQueryFilters()
            .Where(c => !c.AiAutoReplyEnabled
                && c.AiAutoReplyResumeAt != null
                && c.AiAutoReplyResumeAt <= now
                && c.Status == "open"
                && c.DeletedAt == null)
            .OrderBy(c => c.AiAutoReplyResumeAt)
            .Select(c => new { c.Id, c.TenantId })
            .Take(BatchLimit)
            .ToListAsync(ct).ConfigureAwait(false);

        if (due.Count > 0)
        {
            LogResuming(_logger, due.Count);

            foreach (var item in due)
            {
                // Tracked (không AsNoTracking): TryResumeAiAutoReply -> SaveChanges bật lại cờ trước khi trả lời.
                var conv = await _db.Conversations
                    .IgnoreQueryFilters()
                    .Where(c => c.Id == item.Id && c.TenantId == item.TenantId)
                    .FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (conv is null || !conv.TryResumeAiAutoReply(now))
                    continue;
                await _db.SaveChangesAsync(ct).ConfigureAwait(false);

                await _resumer.ReplyToHangingCustomerMessageAsync(item.TenantId, item.Id, ct).ConfigureAwait(false);
            }
        }

        // Recover hanging inbound messages whose AI scheduling failed after commit (or lost in-memory debounce timer).
        // Stateless backoff: a conversation is only eligible while its last message age falls in one of
        // RecoveryWindows, so a failing reply (LLM/send error, closed 24h window) is retried a bounded number
        // of times and anything older than the last window (history, pre-deploy backlog) is never answered.
        // The first window starts at 1 minute so it never races the 6-second AiReplyDebouncer window.
        var w1From = now - RecoveryWindows[0].To; var w1To = now - RecoveryWindows[0].From;
        var w2From = now - RecoveryWindows[1].To; var w2To = now - RecoveryWindows[1].From;
        var w3From = now - RecoveryWindows[2].To; var w3To = now - RecoveryWindows[2].From;
        var hanging = await _db.Conversations
            .IgnoreQueryFilters()
            .Where(c => c.AiAutoReplyEnabled
                && c.Status == "open"
                && c.DeletedAt == null
                && c.LastMessageAt != null
                && ((c.LastMessageAt > w1From && c.LastMessageAt <= w1To)
                    || (c.LastMessageAt > w2From && c.LastMessageAt <= w2To)
                    || (c.LastMessageAt > w3From && c.LastMessageAt <= w3To)))
            // Latest message of any status (blocked included, so a guardrail-blocked reply is not retried)
            // must be a non-empty customer chat message: comment-only and media-only tails are never answered
            // by the resumer, so selecting them would only starve real cases out of the batch.
            .Where(c => _db.Messages
                .IgnoreQueryFilters()
                .Where(m => m.ConversationId == c.Id && m.TenantId == c.TenantId)
                .OrderByDescending(m => m.SentAt)
                .Select(m => m.Direction == "in" && m.MessageType != "comment" && m.Content != "")
                .FirstOrDefault())
            .OrderByDescending(c => c.LastMessageAt)
            .Select(c => new { c.Id, c.TenantId })
            .Take(BatchLimit)
            .ToListAsync(ct).ConfigureAwait(false);

        foreach (var item in hanging)
        {
            await _resumer.ReplyToHangingCustomerMessageAsync(item.TenantId, item.Id, ct).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 12010, Level = LogLevel.Information,
        Message = "AiAutoReplyResumeJob resuming {Count} conversations past their handover pause window")]
    private static partial void LogResuming(ILogger logger, int count);
}
