using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clawbot.Domain.Channels;
using Clawbot.Infrastructure.Channels;
using Clawbot.Infrastructure.Channels.Pancake;
using Clawbot.Infrastructure.Persistence;
using Clawbot.SharedKernel.Channels;
using Clawbot.SharedKernel.Demo;
using Clawbot.SharedKernel.Multitenancy;
using Microsoft.EntityFrameworkCore;

namespace Clawbot.Api.Services;

public sealed partial class PancakePollingService : BackgroundService
{
    private readonly DemoTraceService _traces;
    private readonly DemoRuntimeConfigStore _config;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Clawbot.SharedKernel.Security.IEncryptor _encryptor;
    private readonly ILogger<PancakePollingService> _log;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
    };

    private const string DefaultBaseUrl = PancakeEndpointPolicy.DefaultPublicApiBaseUrl;
    // Chu ky co dinh: moi vong bat dau cach vong truoc PollInterval (tru thoi gian vong da chay).
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    // Pancake v2 conversations co luc tra updated_at/snippet cu (stale) khien gate watermark bo lo tin.
    // Moi SweepInterval (~20s) doc thang messages cua SweepTopConversations hoi thoai gan nhat,
    // bo qua watermark; processed_messages khu trung nen khong ingest trung.
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(20);
    private const int SweepTopConversations = 10;
    // So hoi thoai / tin moi lan keo ve tu Pancake.
    private const int FetchPageSize = 20;
    // Poll cac inbox song song: 1 vong tuan tu 12 inbox mat ~2-3 phut (moi conv 1 HTTP GET noi duoi).
    // Gioi han dong thoi de khong doi het ket noi HttpClient / dinh rate-limit Pancake.
    private const int MaxInboxPollConcurrency = 12;
    private DateTime _lastPollUtc = DateTime.MinValue;

    public PancakePollingService(
        DemoTraceService traces,
        DemoRuntimeConfigStore config,
        IHttpClientFactory httpFactory,
        ILogger<PancakePollingService> log,
        IServiceScopeFactory scopeFactory,
        Clawbot.SharedKernel.Security.IEncryptor encryptor)
    {
        _traces = traces;
        _config = config;
        _httpFactory = httpFactory;
        _scopeFactory = scopeFactory;
        _encryptor = encryptor;
        _log = log;
    }

    [LoggerMessage(EventId = 5001, Level = LogLevel.Information, Message = "PancakePollingService started")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(EventId = 5010, Level = LogLevel.Information, Message = "Polling: found {Count} inboxes with tokens")]
    private static partial void LogPollCount(ILogger logger, int Count);

    [LoggerMessage(EventId = 5002, Level = LogLevel.Warning, Message = "Pancake poll failed: {Msg}")]
    private static partial void LogPollFailed(ILogger logger, string msg);

    [LoggerMessage(EventId = 5008, Level = LogLevel.Information, Message = "Ingested new message {MsgId} from conv {ConvId}")]
    private static partial void LogProcessedNew(ILogger logger, string msgId, string convId);

    [LoggerMessage(EventId = 5009, Level = LogLevel.Warning, Message = "Publish inbound message failed for {MsgId}: {Ex}")]
    private static partial void LogIngestFailed(ILogger logger, string msgId, string ex);

    [LoggerMessage(EventId = 5011, Level = LogLevel.Warning, Message = "Pancake inbox poll failed for {Platform} page {PageId}")]
    private static partial void LogInboxPollFailed(ILogger logger, Exception exception, string platform, string pageId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(_log);
        await Task.Delay(PollInterval, stoppingToken);

        var lastSweepUtc = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // DB inboxes must poll regardless of demo env vars; env-var page is a fallback inside
                var pollStart = DateTime.UtcNow;
                var sweep = pollStart - lastSweepUtc >= SweepInterval;
                var ok = await PollConversationsAsync(_config.Get(), sweep, stoppingToken);
                // Watermark advances only on a clean pass, and to the pass START so nothing lands in a gap
                if (ok) _lastPollUtc = pollStart;
                if (sweep) lastSweepUtc = pollStart;
                var remaining = PollInterval - (DateTime.UtcNow - pollStart);
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                LogPollFailed(_log, ex.Message);
                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }

    private async Task<bool> PollConversationsAsync(DemoRuntimeConfig cfg, bool sweep, CancellationToken ct)
    {
        var configuredBaseUrl = string.IsNullOrEmpty(cfg.PancakeBaseUrl)
            ? DefaultBaseUrl
            : cfg.PancakeBaseUrl;
        var baseUrl = PancakeEndpointPolicy.NormalizeBaseUrl(configuredBaseUrl);
        var client = _httpFactory.CreateClient("Pancake");
        var ok = true;

        // 1. Poll all inboxes with tokens from DB
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Clawbot.Infrastructure.Persistence.AppDbContext>();
            var inboxes = await db.Inboxes
                .IgnoreQueryFilters()
                .Where(i => i.EncryptedAccessToken != null
                    && i.IsActive
                    && i.DeletedAt == null
                    && (i.Platform == "pancake"
                        || i.Platform == "facebook"
                        || i.Platform == "zalo"
                        || i.Platform == "tiktok"
                        || i.Platform == "instagram"))
                .ToListAsync(ct);

            LogPollCount(_log, inboxes.Count);
            ok &= await PollInboxesAsync(client, baseUrl, inboxes, sweep, ct);
        }
        catch (Exception ex)
        {
#pragma warning disable CA1848
            _log.LogWarning(ex, "Failed to poll inboxes from DB, falling back to env-var page");
            ok = false;
        }

        // 2. Fallback: poll the env-var page (demo mode) — khong biet tenant, dung demo resolver
        if (!string.IsNullOrEmpty(cfg.PancakePageId) && !string.IsNullOrEmpty(cfg.PancakePageAccessToken))
        {
            ok &= await PollPageAsync(
                client,
                baseUrl,
                cfg.PancakePageId,
                cfg.PancakePageAccessToken,
                platform: "zalo",
                tenantId: null,
                sweep,
                ct);
        }

        return ok;
    }

    internal async Task<bool> PollInboxesAsync(
        HttpClient client,
        string baseUrl,
        IReadOnlyList<Inbox> inboxes,
        bool sweep,
        CancellationToken ct)
    {
        // Poll tat ca inbox song song (capped) thay vi noi duoi nhau: tin inbound hien trong vai giay
        // thay vi cho het mot vong ~2-3 phut. HttpClient thread-safe cho GET dong thoi; moi conv tu mo
        // DI scope rieng nen EF/publisher khong chia se giua cac task.
        using var gate = new SemaphoreSlim(MaxInboxPollConcurrency);
        var tasks = new List<Task<bool>>(inboxes.Count);
        foreach (var inbox in inboxes)
        {
            if (string.IsNullOrEmpty(inbox.EncryptedAccessToken))
                continue;
            tasks.Add(PollOneInboxAsync(client, baseUrl, inbox, sweep, gate, ct));
        }

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.All(static r => r);
    }

    private async Task<bool> PollOneInboxAsync(
        HttpClient client,
        string baseUrl,
        Inbox inbox,
        bool sweep,
        SemaphoreSlim gate,
        CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Legacy rows may still hold a raw JWT until the startup migrator re-encrypts them.
            var token = Clawbot.Infrastructure.Channels.Pancake.PancakeTokenCipher.DecryptOrRaw(
                _encryptor,
                inbox.EncryptedAccessToken!);
            if (string.IsNullOrEmpty(token))
                return true;

            // Ingest duoi tenant SO HUU inbox; neu dung demo resolver toan cuc, inbox va hoi thoai
            // roi vao 2 tenant khac nhau -> ResolveInboxIdAsync khong khop -> inbox_id NULL -> auto-owner chet.
            return await PollPageAsync(
                client,
                baseUrl,
                inbox.ExternalPageId,
                token,
                inbox.Platform,
                inbox.TenantId,
                sweep,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogInboxPollFailed(_log, ex, inbox.Platform, inbox.ExternalPageId);
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    internal static PancakeSenderMapResult MapSender(
        PancakeMessage message,
        PancakeConversation conversation,
        string pageId)
    {
        var counterpart = GetConversationCounterpart(conversation);
        var senderId = string.IsNullOrWhiteSpace(message.From?.Id) ? null : message.From.Id;
        var effectivePageId = string.IsNullOrWhiteSpace(conversation.PageId) ? pageId : conversation.PageId;
        var isPageSender = senderId is not null
            && (string.Equals(senderId, pageId, StringComparison.Ordinal)
                || string.Equals(senderId, conversation.PageId, StringComparison.Ordinal));
        var isOwner = !string.IsNullOrWhiteSpace(message.From?.AdminId)
            || message.From?.IsAutomated == true
            || isPageSender;
        var externalUserId = senderId
            ?? (isOwner && !string.IsNullOrWhiteSpace(effectivePageId) ? effectivePageId : counterpart.Id)
            ?? "unknown";
        var isInboundFallback = senderId is null && !isOwner;
        var senderName = isInboundFallback ? counterpart.Name : message.From?.Name;
        var senderAvatar = isInboundFallback ? counterpart.AvatarUrl : message.From?.AvatarUrl;
        var metadata = new Dictionary<string, string>
        {
            ["sender_id"] = externalUserId,
            ["page_id"] = effectivePageId,
        };

        if (!string.IsNullOrWhiteSpace(counterpart.Id)) metadata["customer_id"] = counterpart.Id;
        if (!string.IsNullOrWhiteSpace(senderName)) metadata["sender_name"] = senderName;
        if (!string.IsNullOrWhiteSpace(senderAvatar)) metadata["sender_avatar_url"] = senderAvatar;
        if (isOwner) metadata["is_owner"] = "true";

        return new PancakeSenderMapResult(externalUserId, metadata);
    }

    private static (string? Id, string? Name, string? AvatarUrl) GetConversationCounterpart(
        PancakeConversation conversation)
    {
        var customer = conversation.From?.IsGroup != true && conversation.Customers is { Count: > 0 }
            ? conversation.Customers[0]
            : null;
        return (
            string.IsNullOrWhiteSpace(customer?.Id) ? conversation.From?.Id : customer.Id,
            string.IsNullOrWhiteSpace(customer?.Name) ? conversation.From?.Name : customer.Name,
            string.IsNullOrWhiteSpace(customer?.AvatarUrl) ? conversation.From?.AvatarUrl : customer.AvatarUrl);
    }

    private async Task<bool> PollPageAsync(
        HttpClient client,
        string baseUrl,
        string pageId,
        string token,
        string platform,
        Guid? tenantId,
        bool sweep,
        CancellationToken ct)
    {
        var ok = true;
        var convUrl = $"https://pages.fm/api/public_api/v2/pages/{pageId}/conversations?page_access_token={token}&per_page={FetchPageSize}";
        var convResp = await client.GetAsync(convUrl, ct);
        if (!convResp.IsSuccessStatusCode) return false;

        var json = await convResp.Content.ReadAsStringAsync(ct);
        var resp = JsonSerializer.Deserialize<PancakeConversationsResponse>(json, JsonOpts);
        if (resp?.Success == false || resp?.Conversations is null) return false;

        // Vet hoi thoai nhom da ton tai truoc khi co Conversation.IsGroup (2026-08-23): list API luon
        // tra conv.From.IsGroup du hoi thoai co tin moi hay khong, nen backfill ngay tai day thay vi
        // cho tu ChannelMessageIngestor (chi chay khi co tin moi -> nhom im lang khong bao gio duoc vet).
        await BackfillGroupFlagsAsync(resp.Conversations, pageId, platform, tenantId, ct).ConfigureAwait(false);

        var convIndex = 0;
        foreach (var conv in resp.Conversations)
        {
            // Sweep: doc messages truc tiep cho cac hoi thoai dau danh sach du updated_at cu,
            // vi list endpoint cua Pancake co the tra du lieu stale (bug quan sat 2026-07-07)
            var inSweep = sweep && convIndex < SweepTopConversations;
            convIndex++;
            if (conv.UpdatedAt <= _lastPollUtc && !inSweep) continue;
            var snippet = conv.Snippet ?? "";
            if (string.IsNullOrWhiteSpace(snippet) && !inSweep) continue;

            var msgUrl = $"{baseUrl}/pages/{pageId}/conversations/{conv.Id}/messages?page_access_token={token}&limit={FetchPageSize}";
            var msgResp = await client.GetAsync(msgUrl, ct);
            if (!msgResp.IsSuccessStatusCode)
            {
                ok = false;
                continue;
            }
            var msgJson = await msgResp.Content.ReadAsStringAsync(ct);
            var msgData = JsonSerializer.Deserialize<PancakeMessagesResponse>(msgJson, JsonOpts);
            if (msgData?.Success == false || msgData?.Messages is null)
            {
                ok = false;
                continue;
            }
            var convId = conv.Id ?? "unknown";
            var messages = msgData?.Messages;
            if (messages is null || messages.Length == 0) continue;
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Clawbot.Infrastructure.Persistence.AppDbContext>();
            // Publish qua RabbitMQ (EF bus outbox): SaveChanges ghi ProcessedMessages + outbox atomically,
            // ChannelInboundMessageConsumer lo phan ingest (ordered, co retry)
            var publisher = scope.ServiceProvider.GetRequiredService<MassTransit.IPublishEndpoint>();
            // Inbox path: tenant so huu inbox. Env-var fallback: khong biet tenant -> demo resolver.
            var resolvedTenantId = tenantId
                ?? await scope.ServiceProvider.GetRequiredService<Clawbot.SharedKernel.Multitenancy.ITenantResolver>()
                    .ResolveTenantIdAsync(ct);

            // Batch-load already processed message IDs for this conversation
            var processedIds = (await db.ProcessedMessages
                .Where(p => p.TenantId == resolvedTenantId && p.Platform == platform && p.ConversationExternalId == convId)
                .Select(p => p.ExternalMessageId)
                .ToListAsync(ct))
                .ToHashSet();

            var newCount = 0;
            foreach (var msg in messages)
            {
                if (msg?.Id is null) continue;
                if (processedIds.Contains(msg.Id)) continue;
                processedIds.Add(msg.Id);

                try
                {

                    var metadata = new Dictionary<string, string>
                    {
                        ["external_message_id"] = msg.Id,
                        ["content_type"] = "text",
                    };

                    var sender = MapSender(msg, conv, pageId);
                    foreach (var pair in sender.Metadata)
                    {
                        metadata[pair.Key] = pair.Value;
                    }

                    // Conversation counterpart (group or 1-1 customer): authoritative for the left-list contact
                    var counterpart = GetConversationCounterpart(conv);
                    if (!string.IsNullOrEmpty(counterpart.Name)) metadata["conversation_name"] = counterpart.Name;
                    if (!string.IsNullOrEmpty(counterpart.AvatarUrl)) metadata["conversation_avatar_url"] = counterpart.AvatarUrl;
                    if (conv.From?.IsGroup == true) metadata["is_group"] = "true";
                    if (conv.From?.Id is { Length: > 0 } fromId) metadata["from_id"] = fromId;

                    // Parse attachments for rich content
                    // Use per-message text; fallback to conv.Snippet when msg.Message is empty
                    string text = !string.IsNullOrWhiteSpace(msg.Message) ? msg.Message! : snippet;
                    if (msg.Attachments != null && msg.Attachments.Count > 0)
                    {
                        var att = msg.Attachments[0];
                        switch (att.Type)
                        {
                            case "photo":
                                metadata["content_type"] = "photo";
                                text = att.Url ?? "";
                                break;
                            case "sticker":
                                metadata["content_type"] = "sticker";
                                text = att.Url ?? "";
                                break;
                            case "document":
                                metadata["content_type"] = "document";
                                text = att.Name ?? "Tai lieu";
                                if (!string.IsNullOrEmpty(att.Url)) metadata["attachment_url"] = att.Url;
                                break;
                            case "audio":
                                metadata["content_type"] = "audio";
                                text = att.Name ?? "Am thanh";
                                if (!string.IsNullOrEmpty(att.Url)) metadata["attachment_url"] = att.Url;
                                break;
                            case "video":
                                metadata["content_type"] = "video";
                                text = att.Name ?? "Video";
                                if (!string.IsNullOrEmpty(att.Url)) metadata["attachment_url"] = att.Url;
                                break;
                            case "pzl_chat_recommended":
                                metadata["content_type"] = "call_missed";
                                text = "Cuoc goi nhlo";
                                break;
                        }
                    }

                    // Comment auto-reply: conversation type COMMENT (list API có type + post_id) phải mang
                    // messageType=comment + ParentPostId — thiếu là ingest thành tin text thường và
                    // CommentAutoReplyJob không bao giờ thấy comment từ đường polling.
                    var isComment = string.Equals(conv.Type, "COMMENT", StringComparison.OrdinalIgnoreCase);
                    var channelMsg = new Clawbot.SharedKernel.Channels.ChannelMessage(
                        Channel: platform, ExternalThreadId: $"{pageId}:{convId}",
                        ExternalUserId: sender.ExternalUserId, Text: text,
                        SentAt: msg.InsertedAt.HasValue ? new DateTimeOffset(msg.InsertedAt.Value, TimeSpan.Zero) : (conv.UpdatedAt.HasValue ? new DateTimeOffset(conv.UpdatedAt.Value, TimeSpan.Zero) : DateTimeOffset.UtcNow),
                        Metadata: metadata,
                        MessageType: isComment ? "comment" : "text",
                        ParentPostId: isComment ? conv.PostId : null);
                    await publisher.Publish(new Clawbot.SharedKernel.Channels.ChannelInboundMessageReceived(resolvedTenantId, channelMsg), ct);
                    db.ProcessedMessages.Add(new ProcessedMessage(resolvedTenantId, platform, msg.Id, convId));
                    LogProcessedNew(_log, msg.Id, convId);
                    newCount++;
                }
                catch (Exception ex)
                {
                    ok = false;
                    LogIngestFailed(_log, msg.Id, ex.Message);
                }
            }

            // Sweep vong lai hoi thoai da xu ly het: khong co gi de luu, khong tao trace rac
            if (newCount == 0) continue;

            // Flush: ProcessedMessages marks + outbox messages in one transaction
            await db.SaveChangesAsync(ct);

            var traceId = await _traces.CreateTraceAsync();
            await _traces.AppendStepAsync(traceId, new DemoTraceStep
            {
                Layer = "pancake_poll",
                Status = DemoTraceStepStatus.Success,
                Output = new() { ["action"] = "inbound_message", ["platform"] = platform, ["text"] = "[REDACTED]", ["conversation_id"] = convId, ["message_count"] = conv.MessageCount },
            });
            await _traces.CompleteTraceAsync(traceId);
        }

        return ok;
    }

    // Backfill Conversation.IsGroup tu list API cho hoi thoai da ton tai truoc khi co cot nay, hoac
    // hoi thoai nhom im lang (khong co tin moi de tu qua nhanh ChannelMessageIngestor). An toan de
    // goi moi vong poll: chi update hang co is_group=false trong DB nhung Pancake bao IsGroup=true.
    private async Task BackfillGroupFlagsAsync(
        PancakeConversation[] conversations, string pageId, string platform, Guid? tenantId, CancellationToken ct)
    {
        var groupThreadIds = conversations
            .Where(c => c.From?.IsGroup == true && !string.IsNullOrEmpty(c.Id))
            .Select(c => $"{pageId}:{c.Id}")
            .ToList();
        if (groupThreadIds.Count == 0) return;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Clawbot.Infrastructure.Persistence.AppDbContext>();
        var resolvedTenantId = tenantId
            ?? await scope.ServiceProvider.GetRequiredService<Clawbot.SharedKernel.Multitenancy.ITenantResolver>()
                .ResolveTenantIdAsync(ct).ConfigureAwait(false);

        var staleGroups = await db.Conversations
            .IgnoreQueryFilters()
            .Where(c => c.TenantId == resolvedTenantId && c.Platform == platform
                && groupThreadIds.Contains(c.ExternalThreadId) && !c.IsGroup)
            .ToListAsync(ct).ConfigureAwait(false);
        if (staleGroups.Count == 0) return;

        foreach (var c in staleGroups) c.MarkGroup();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    internal sealed record PancakeSenderMapResult(
        string ExternalUserId,
        IReadOnlyDictionary<string, string> Metadata);
    public sealed record PancakeConversationsResponse(bool? Success, PancakeConversation[]? Conversations);
    public sealed record PancakeMessagesResponse(bool? Success, PancakeMessage[]? Messages);
    public sealed record PancakeMessage(
        string? Id,
        string? Message,
        PancakeMessageSender? From,
        IReadOnlyList<PancakeAttachment>? Attachments,
        DateTime? InsertedAt);
    public sealed record PancakeMessageSender(
        string? Id,
        string? Name,
        string? AvatarUrl,
        bool? IsGroup,
        string? AdminId,
        bool? IsAutomated);
    public sealed record PancakeAttachment(
        string? Type,
        string? Url,
        string? OriginUrl,
        string? Name,
        string? MimeType,
        PancakeImageData? ImageData);
    public sealed record PancakeImageData(int? Width, int? Height);


    public sealed record PancakeFrom(
        string? Id,
        string? Name,
        string? AvatarUrl,
        bool? IsGroup);


    public sealed record PancakeLastSentBy(
        string? Id,
        string? Name,
        string? DisplayName,
        string? AvatarUrl,
        string? AdminName);


    public sealed record PancakeCustomer(
        string? Id,
        string? Name,
        string? AvatarUrl,
        string? FbId);

    public sealed record PancakeConversation(
        string? Id, string? Type, string? Snippet, int? MessageCount,
        DateTime? UpdatedAt, DateTime? InsertedAt, string? PageId,
        PancakeFrom? From, PancakeLastSentBy? LastSentBy,
        IReadOnlyList<PancakeCustomer>? Customers,
        string? PostId = null);
}
