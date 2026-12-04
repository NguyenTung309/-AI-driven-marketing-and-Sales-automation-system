using System.Text.Json;
using System.Text.Json.Serialization;
using Clawbot.SharedKernel.Channels;

namespace Clawbot.Infrastructure.Channels.Pancake;

public sealed record PancakeWebhookEnvelope(
    string EventType,
    string? PageId,
    DateTimeOffset? Timestamp,
    string? ConnectStatus,
    ChannelMessage? Message);

// Format webhook của Pancake (developer.pancake.biz/webhook): {event_type, page_id, timestamp?, data{...}}.
// Chỉ đọc các trường cần; các trường kiểu lỏng (read_watermarks object/array/null, post.attachments) không deserialize.
public static class PancakeWebhookParser
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public static PancakeWebhookEnvelope? ParseEnvelope(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody)) return null;

        Payload? payload;
        try { payload = JsonSerializer.Deserialize<Payload>(rawBody, JsonOpts); }
        catch (JsonException) { return null; }
        if (payload is null || string.IsNullOrWhiteSpace(payload.EventType)) return null;

        var eventType = payload.EventType.Trim().ToLowerInvariant();
        var pageId = string.IsNullOrWhiteSpace(payload.PageId) ? payload.Data?.PageId : payload.PageId;
        DateTimeOffset? timestamp = payload.Timestamp is { } ts ? DateTimeOffset.FromUnixTimeSeconds(ts) : null;
        var message = eventType == "messaging" ? MapMessage(payload, pageId) : null;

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

    private static ChannelMessage? MapMessage(Payload payload, string? pageIdOrNull)
    {
        if (payload.Data?.Message is not { } m) return null;
        var conv = payload.Data.Conversation;
        var pageId = pageIdOrNull ?? m.PageId ?? string.Empty;
        var convId = conv?.Id ?? m.ConversationId ?? string.Empty;
        if (string.IsNullOrEmpty(convId)) return null;

        var senderId = m.From?.Id ?? string.Empty;
        var meta = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["event_type"] = "messaging",
            ["content_type"] = "text",
        };
        if (!string.IsNullOrEmpty(m.Id)) meta["external_message_id"] = m.Id;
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
        text = ApplyFirstAttachment(m.Attachments, meta, text);
        if (string.IsNullOrWhiteSpace(m.Id)) return null;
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

    // Cùng quy tắc với đường polling cũ để UI hiển thị như trước.
    private static string ApplyFirstAttachment(JsonElement? attachments, Dictionary<string, string> meta, string text)
    {
        if (attachments is not { ValueKind: JsonValueKind.Array } arr || arr.GetArrayLength() == 0) return text;
        var att = arr[0];
        if (att.ValueKind != JsonValueKind.Object) return text;
        var type = ReadString(att, "type");
        var url = ReadString(att, "url");

        switch (type)
        {
            case "photo":
            case "sticker":
                meta["content_type"] = type;
                if (Uri.TryCreate(url, UriKind.Absolute, out var imageUri)
                    && (imageUri.Scheme == "https" || imageUri.Scheme == "http"))
                    meta["attachment_url"] = imageUri.AbsoluteUri;
                return text;
            case "document":
            case "audio":
            case "video":
                meta["content_type"] = type;
                if (Uri.TryCreate(url, UriKind.Absolute, out var mediaUri)
                    && (mediaUri.Scheme == "https" || mediaUri.Scheme == "http"))
                    meta["attachment_url"] = mediaUri.AbsoluteUri;
                return text;
            default:
                if (Uri.TryCreate(url, UriKind.Absolute, out var otherUri)
                    && (otherUri.Scheme == "https" || otherUri.Scheme == "http"))
                {
                    meta["content_type"] = "document";
                    meta["attachment_url"] = otherUri.AbsoluteUri;
                }
                return text;
        }
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private sealed record Payload(
        [property: JsonPropertyName("event_type")] string? EventType,
        [property: JsonPropertyName("page_id")] string? PageId,
        [property: JsonPropertyName("timestamp")] long? Timestamp,
        [property: JsonPropertyName("data")] Data? Data);

    private sealed record Data(
        [property: JsonPropertyName("conversation")] Conversation? Conversation,
        [property: JsonPropertyName("message")] WebhookMessage? Message,
        [property: JsonPropertyName("post")] Post? Post,
        [property: JsonPropertyName("connect_status")] string? ConnectStatus,
        [property: JsonPropertyName("page_id")] string? PageId);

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
