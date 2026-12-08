using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clawbot.SharedKernel.Channels;
using Microsoft.Extensions.Logging;

namespace Clawbot.Infrastructure.Channels.Pancake;

public sealed record PancakeWebhookEnvelope(
    string EventType,
    string? PageId,
    DateTimeOffset? Timestamp,
    string? ConnectStatus,
    ChannelMessage? Message);

// Format webhook của Pancake (developer.pancake.biz/webhook): {event_type, page_id, timestamp?, data{...}}.
// Chỉ đọc các trường cần; các trường kiểu lỏng (read_watermarks object/array/null, post.attachments) không deserialize.
public static partial class PancakeWebhookParser
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public static PancakeWebhookEnvelope? ParseEnvelope(string rawBody, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(rawBody)) return null;

        Payload? payload;
        try { payload = JsonSerializer.Deserialize<Payload>(rawBody, JsonOpts); }
        catch (JsonException) { return null; }
        if (payload is null || string.IsNullOrWhiteSpace(payload.EventType)) return null;

        var eventType = payload.EventType.Trim().ToLowerInvariant();
        var topPageId = ReadStringOrNumber(payload.PageId);
        var pageId = string.IsNullOrWhiteSpace(topPageId) ? ReadStringOrNumber(payload.Data?.PageId) : topPageId;
        var timestamp = ReadUnixTimestamp(payload.Timestamp);
        var message = eventType == "messaging" ? MapMessage(payload, pageId, logger) : null;

        return new PancakeWebhookEnvelope(eventType, pageId, timestamp, payload.Data?.ConnectStatus, message);
    }

    // Pancake prefix page id theo nền tảng; FB page id thuần số.
    public static string PlatformFromPageId(string pageId)
    {
        if (pageId.StartsWith("pzl_", StringComparison.OrdinalIgnoreCase)) return "zalo";
        if (pageId.StartsWith("tt_", StringComparison.OrdinalIgnoreCase)) return "tiktok";
        if (pageId.StartsWith("ttm_", StringComparison.OrdinalIgnoreCase)) return "tiktok";
        if (pageId.StartsWith("ig_", StringComparison.OrdinalIgnoreCase)) return "instagram";
        return "facebook";
    }

    private static ChannelMessage? MapMessage(Payload payload, string? pageIdOrNull, ILogger? logger)
    {
        if (payload.Data?.Message is not { } m) return null;
        var conv = payload.Data.Conversation;
        var pageId = pageIdOrNull ?? m.PageId ?? string.Empty;
        var convId = conv?.Id ?? m.ConversationId ?? string.Empty;
        if (string.IsNullOrWhiteSpace(convId))
        {
            if (logger is not null) LogSkippedMessage(logger, "missing_conversation_id");
            return null;
        }
        if (string.IsNullOrWhiteSpace(m.Id))
        {
            if (logger is not null) LogSkippedMessage(logger, "missing_external_message_id");
            return null;
        }

        var senderId = m.From?.Id ?? string.Empty;
        var meta = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["event_type"] = "messaging",
            ["content_type"] = "text",
            ["external_message_id"] = m.Id,
        };
        if (!string.IsNullOrEmpty(pageId)) meta["page_id"] = pageId;
        if (!string.IsNullOrEmpty(senderId)) meta["sender_id"] = senderId;
        if (!string.IsNullOrEmpty(m.From?.Name)) meta["sender_name"] = m.From.Name;
        // Page tự rep (echo): cùng cờ is_owner như đường cũ để ingestor set direction=out và không auto-reply.
        if (!string.IsNullOrEmpty(senderId) && string.Equals(senderId, pageId, StringComparison.Ordinal))
            meta["is_owner"] = "true";
        // Khách khởi tạo hội thoại: nguồn tên/ID cho contact ở danh sách bên trái.
        if (!string.IsNullOrEmpty(conv?.From?.Name)) meta["conversation_name"] = conv.From.Name;
        if (!string.IsNullOrEmpty(conv?.From?.Id)) meta["from_id"] = conv.From.Id;

        var text = !string.IsNullOrWhiteSpace(m.Message) ? m.Message! : m.OriginalMessage ?? string.Empty;
        text = ApplyFirstAttachment(m.Attachments, meta, text, logger);
        if (string.IsNullOrWhiteSpace(text) && !meta.ContainsKey("attachment_url")) return null;

        // Docs có ví dụ conversation.type=INBOX nhưng post có dữ liệu: quyết định theo message.type.
        var isComment = string.Equals(m.Type ?? conv?.Type, "COMMENT", StringComparison.OrdinalIgnoreCase);
        var postId = payload.Data.Post?.Id ?? conv?.PostId;

        return new ChannelMessage(
            Channel: PlatformFromPageId(pageId),
            ExternalThreadId: string.IsNullOrEmpty(pageId) ? convId : $"{pageId}:{convId}",
            ExternalUserId: senderId,
            Text: text,
            SentAt: m.InsertedAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(m.InsertedAt.Value, DateTimeKind.Utc)) : DateTimeOffset.UtcNow,
            Metadata: meta,
            MessageType: isComment ? "comment" : "text",
            ParentPostId: isComment ? postId : null);
    }

    // Giữ single-attachment contract: chỉ map attachment đầu tiên, không thay thế caption/text.
    private static string ApplyFirstAttachment(JsonElement? attachments, Dictionary<string, string> meta, string text, ILogger? logger)
    {
        if (attachments is not { ValueKind: JsonValueKind.Array } arr || arr.GetArrayLength() == 0) return text;
        if (arr.GetArrayLength() > 1 && logger is not null)
            LogOmittedAttachments(logger, arr.GetArrayLength() - 1);

        var att = arr[0];
        if (att.ValueKind != JsonValueKind.Object) return text;
        var type = ReadString(att, "type")?.Trim().ToLowerInvariant();
        var url = ReadString(att, "url");
        var name = ReadString(att, "name") ?? ReadString(att, "file_name") ?? ReadString(att, "filename");

        if (!TryGetSafeHttpUrl(url, out var safeUrl))
        {
            if (!string.IsNullOrWhiteSpace(url) && logger is not null)
                LogUnsafeAttachmentUrl(logger, type ?? "unknown");
            return text;
        }

        meta["content_type"] = type switch
        {
            "photo" or "sticker" or "audio" or "video" => type,
            "document" or "file" => "document",
            _ => "document",
        };
        meta["attachment_url"] = safeUrl;
        if (!string.IsNullOrWhiteSpace(name))
            meta["attachment_name"] = name;

        return text;
    }

    private static bool TryGetSafeHttpUrl(string? url, out string safeUrl)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            safeUrl = uri.AbsoluteUri;
            return true;
        }
        safeUrl = string.Empty;
        return false;
    }

    [LoggerMessage(EventId = 3101, Level = LogLevel.Warning, Message = "Skipping Pancake webhook message: {Reason}")]
    private static partial void LogSkippedMessage(ILogger logger, string reason);

    [LoggerMessage(EventId = 3102, Level = LogLevel.Warning, Message = "Pancake webhook message had {OmittedCount} omitted attachment(s); only first attachment is mapped")]
    private static partial void LogOmittedAttachments(ILogger logger, int omittedCount);

    [LoggerMessage(EventId = 3103, Level = LogLevel.Warning, Message = "Skipping unsafe_attachment_url for content_type {ContentType}")]
    private static partial void LogUnsafeAttachmentUrl(ILogger logger, string contentType);

    // Envelope fields are read leniently: a numeric page_id or a string/millisecond timestamp must not drop
    // the whole event (strict typed deserialization would throw and lose it).
    private static string? ReadStringOrNumber(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.String } v => v.GetString(),
        { ValueKind: JsonValueKind.Number } v => v.GetRawText(),
        _ => null,
    };

    private static DateTimeOffset? ReadUnixTimestamp(JsonElement? value)
    {
        long n;
        if (value is { ValueKind: JsonValueKind.Number } num && num.TryGetInt64(out var parsedNumber))
            n = parsedNumber;
        else if (value is { ValueKind: JsonValueKind.String } str
            && long.TryParse(str.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedString))
            n = parsedString;
        else
            return null;

        // 13-digit values are milliseconds; seconds stay 10 digits until year 5138.
        if (n >= 100_000_000_000) n /= 1000;
        return n > 0 && n <= MaxUnixSeconds ? DateTimeOffset.FromUnixTimeSeconds(n) : null;
    }

    private static readonly long MaxUnixSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private sealed record Payload(
        [property: JsonPropertyName("event_type")] string? EventType,
        [property: JsonPropertyName("page_id")] JsonElement? PageId,
        [property: JsonPropertyName("timestamp")] JsonElement? Timestamp,
        [property: JsonPropertyName("data")] Data? Data);

    private sealed record Data(
        [property: JsonPropertyName("conversation")] Conversation? Conversation,
        [property: JsonPropertyName("message")] WebhookMessage? Message,
        [property: JsonPropertyName("post")] Post? Post,
        [property: JsonPropertyName("connect_status")] string? ConnectStatus,
        [property: JsonPropertyName("page_id")] JsonElement? PageId);

    private sealed record Conversation(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("post_id")] string? PostId,
        [property: JsonPropertyName("from")] Party? From);

    private sealed record WebhookMessage(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("conversation_id")] string? ConversationId,
        [property: JsonPropertyName("page_id")] string? PageId,
        [property: JsonPropertyName("message")] string? Message,
        [property: JsonPropertyName("original_message")] string? OriginalMessage,
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("inserted_at")] DateTime? InsertedAt,
        [property: JsonPropertyName("from")] Party? From,
        [property: JsonPropertyName("attachments")] JsonElement? Attachments);

    private sealed record Party(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("name")] string? Name);

    private sealed record Post([property: JsonPropertyName("id")] string? Id);
}
