# Pancake Unified Webhook Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Một URL webhook `/webhooks/pancake/{token}` nhận mọi event từ mọi tài khoản Pancake, tự định tuyến theo `page_id` tới mọi tenant/inbox khớp, thay hoàn toàn polling.

**Architecture:** nginx -> Gateway -> token/IP guard -> handler -> await IBus.Publish -> RabbitMQ -> existing consumer -> DB/SignalR/AI. No SQL outbox in Pancake webhook ingress. connect_status is saved directly to SQL. Authenticated requests return 200, including publish failures (possible message loss).

**Tech Stack:** .NET 8, EF Core + SQL Server, MassTransit/RabbitMQ direct publishing, YARP, nginx, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-04-pancake-unified-webhook-design.md`

## Global Constraints

- D6 có ngoại lệ body vượt 1 MiB (413); Task 5 kiểm cả chunked. Task 3 validate IP sai/proxy âm; Task 6 chặn public API/Gateway và redact token trên access log/tracing. Test trước cutover.
- Áp dụng đầy đủ SPEC §5.5–5.6. Giới hạn một attachment hiện có, giữ caption; không triển khai composer gửi media, history/reconciliation hay outbox cho webhook.
- Execution order: batch A = Tasks 1-6 (webhook core); batch B = Tasks 7-10 (media, reconnect, AI, broker gate); batch C = Tasks 11-12 (remove polling, final verification). Complete batch B before Task 11.

- Publish trực tiếp qua `IBus`, không tạo SQL outbox row cho webhook Pancake. Không xóa cấu hình/bảng outbox dùng bởi domain events, Meta hoặc luồng khác.
- Ngân sách publish cho toàn bộ fan-out là 5 giây, dùng linked cancellation token. Broker lỗi: log tenant + external message ID, thử tenant sau khi còn thời gian; vẫn HTTP 200 theo D6. Không có cơ chế lưu bù khi publish thất bại; fan-out có thể thành công một phần.
- Test handler dùng `IBus` giả; assertion publish dùng `Arg.Any<CancellationToken>()` vì handler tạo linked token. Bổ sung test lỗi một tenant, timeout và tenant khác vẫn được thử khi còn thời gian.
- Bổ sung integration với RabbitMQ thật: consumer nhận tin dù nhánh messaging không gọi SaveChangesAsync và không tạo SQL outbox row. Kiểm tra broker ngừng/timeout vẫn kết thúc theo ngân sách publish, trả 200 và log đúng; không tuyên bố không mất tin khi broker lỗi.
- DDL trong `deploy/migrations/` là nguồn schema; EF chỉ ánh xạ. Không `EnsureCreated`, không EF migration.
- Script DDL: một `SqlCommand`, không `GO`, chạy lại an toàn (`IF COL_LENGTH(...) IS NULL`).
- Không log token, path thật chứa token, nội dung tin, URL media.
- Await IBus.Publish directly (broker confirmation); do not use scoped IPublishEndpoint intercepted by UseBusOutbox. Messaging does not call SaveChangesAsync. Keep existing outbox configuration for other flows. No Hangfire fallback.
- Xác thực đúng → luôn HTTP `200`. Sai token/IP hoặc token cấu hình < 32 ký tự → `404`.
- IP Pancake mặc định: `203.171.22.6`. Section cấu hình: `Pancake:Webhook` (`Token`, `AllowedIps` chuỗi phân cách dấu phẩy, `TrustedProxyCount` mặc định `2`).
- Xử lý `messaging` + `connect_status`; event khác chỉ log.
- Commit message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Branch: `feat/pancake-webhook`. Integration test (`ApiTestFactory`) cần SQL Server theo connection string trong `tests/Clawbot.Api.Tests/Integration/ApiTestFactory.cs`.

## File Map

Review focus: missing binding (Task 10); media (Task 7); reconnect (Task 8); AI recovery/echo (Task 9); invalid IP/XFF/body (Tasks 3/5/6); shared-page policy (Task 10).

File bổ sung của Tasks 7–10: `src/shared/Clawbot.Infrastructure/Channels/ChannelMessageIngestor.cs`, `src/frontend/clawbot-web/src/features/conversations/useInboxRealtime.ts`, `ConversationsPage.tsx` cùng thư mục; consumer/resumer/job hiện có chỉ sửa khi test chứng minh cần. File test được liệt kê riêng tại từng task.

| File | Hành động | Trách nhiệm |
|---|---|---|
| `deploy/migrations/0126_inboxes_connection_status.sql` | Create | Cột `connection_status`, `connection_status_at` |
| `src/shared/Clawbot.Domain/Channels/Inbox.cs` | Modify | `ConnectionStatus`, `ConnectionStatusAt`, `ApplyConnectionStatus` |
| `src/shared/Clawbot.Infrastructure/Persistence/Configurations/DomainModelConfigurations.cs` | Modify | Map 2 cột |
| `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeWebhookParser.cs` | Create | Parse envelope + map `ChannelMessage` |
| `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeChannelAdapter.cs` | Modify | Bỏ parser riêng, gọi `PancakeWebhookParser` |
| `src/shared/Clawbot.Infrastructure/Messaging/ChannelInboundMessageConsumer.cs` | Modify | Comment nguồn publish |
| `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeWebhookOptions.cs` | Create | Options |
| `src/api/Clawbot.Api/Endpoints/PancakeWebhookGuard.cs` | Create | Token + IP |
| `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeWebhookHandler.cs` | Create | Định tuyến, fan-out, publish RabbitMQ, connect_status |
| `src/api/Clawbot.Api/Endpoints/WebhookEndpoints.cs` | Rewrite | Route mới |
| `src/gateway/Clawbot.Gateway/*` | Modify/Delete | Route mới, xóa HMAC middleware |
| `deploy/nginx/clawbot.conf`, compose, `.env*.example`, scripts | Modify/Delete | Wiring deploy |
| `src/api/Clawbot.Api/Services/PancakePollingService.cs` + tests | Delete | Bỏ polling |
| `src/api/Clawbot.Api/Services/ChannelHealthService.cs` | Modify | Check token + connection |

---

### Task 1: Inbox connection status (DDL + domain + EF)

- [ ] Add tests: missing connect_status timestamp cannot overwrite a recorded state; no prior event renders unknown.


**Files:**
- Create: `deploy/migrations/0126_inboxes_connection_status.sql`
- Modify: `src/shared/Clawbot.Domain/Channels/Inbox.cs`
- Modify: `src/shared/Clawbot.Infrastructure/Persistence/Configurations/DomainModelConfigurations.cs:1132-1151`
- Test: `tests/Clawbot.Domain.Tests/Channels/InboxTests.cs`

**Interfaces:**
- Produces: `Inbox.ConnectionStatus : string?`, `Inbox.ConnectionStatusAt : DateTimeOffset?`, `bool Inbox.ApplyConnectionStatus(string status, DateTimeOffset at)` (true nếu đã ghi).

- [ ] **Step 1: Write the failing test** — thêm vào cuối class trong `InboxTests.cs`:

```csharp
    [Fact]
    public void ApplyConnectionStatus_FirstEvent_IsStored()
    {
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");
        var at = new DateTimeOffset(2026, 12, 4, 1, 0, 0, TimeSpan.Zero);

        inbox.ApplyConnectionStatus("disconnected", at).Should().BeTrue();

        inbox.ConnectionStatus.Should().Be("disconnected");
        inbox.ConnectionStatusAt.Should().Be(at);
    }

    [Fact]
    public void ApplyConnectionStatus_OlderEvent_IsIgnored()
    {
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");
        var newer = new DateTimeOffset(2026, 12, 4, 2, 0, 0, TimeSpan.Zero);
        inbox.ApplyConnectionStatus("connected", newer);

        inbox.ApplyConnectionStatus("disconnected", newer.AddMinutes(-5)).Should().BeFalse();

        inbox.ConnectionStatus.Should().Be("connected");
        inbox.ConnectionStatusAt.Should().Be(newer);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    public void ApplyConnectionStatus_InvalidStatus_Throws(string status)
    {
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");

        var act = () => inbox.ApplyConnectionStatus(status, DateTimeOffset.UtcNow);

        act.Should().Throw<ArgumentException>();
    }
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Clawbot.Domain.Tests --filter "FullyQualifiedName~InboxTests.ApplyConnectionStatus"`
Expected: build FAIL — `'Inbox' does not contain a definition for 'ApplyConnectionStatus'`.

- [ ] **Step 3: Implement** — trong `Inbox.cs`, thêm property sau `PageTokenMintedAt`:

```csharp
    // Trạng thái kết nối page ↔ nền tảng do webhook connect_status của Pancake báo ("connected"/"disconnected").
    public string? ConnectionStatus { get; private set; }
    public DateTimeOffset? ConnectionStatusAt { get; private set; }
```

và method sau `SetSenderId`:

```csharp
    // Webhook có thể đến lệch thứ tự: chỉ ghi khi event mới hơn trạng thái đang lưu.
    public bool ApplyConnectionStatus(string status, DateTimeOffset at)
    {
        if (status is not ("connected" or "disconnected"))
            throw new ArgumentException($"Unsupported connection status '{status}'.", nameof(status));
        if (ConnectionStatusAt is { } current && at <= current)
            return false;
        ConnectionStatus = status;
        ConnectionStatusAt = at;
        return true;
    }
```

Trong `InboxConfiguration.Configure` thêm sau dòng `PageTokenMintedAt`:

```csharp
        builder.Property(x => x.ConnectionStatus).HasColumnName("connection_status").HasMaxLength(16);
        builder.Property(x => x.ConnectionStatusAt).HasColumnName("connection_status_at");
```

Tạo `deploy/migrations/0126_inboxes_connection_status.sql`:

```sql
-- Trang thai ket noi page <-> nen tang, cap nhat tu webhook connect_status cua Pancake.
-- One SqlCommand, no GO. Safe to re-run.

IF OBJECT_ID(N'dbo.inboxes', N'U') IS NOT NULL
BEGIN
    IF COL_LENGTH(N'dbo.inboxes', N'connection_status') IS NULL
        ALTER TABLE dbo.inboxes ADD connection_status NVARCHAR(16) NULL;
    IF COL_LENGTH(N'dbo.inboxes', N'connection_status_at') IS NULL
        ALTER TABLE dbo.inboxes ADD connection_status_at DATETIMEOFFSET NULL;
END
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/Clawbot.Domain.Tests --filter "FullyQualifiedName~InboxTests"`
Expected: PASS (tất cả test InboxTests).

- [ ] **Step 5: Apply DDL on local DB** — Run: `pwsh deploy/apply-migrations.ps1` (đọc header script trước để biết tham số). Expected: `0126_inboxes_connection_status.sql` applied, không lỗi.

- [ ] **Step 6: Commit**

```bash
git add deploy/migrations/0126_inboxes_connection_status.sql src/shared/Clawbot.Domain/Channels/Inbox.cs src/shared/Clawbot.Infrastructure/Persistence/Configurations/DomainModelConfigurations.cs tests/Clawbot.Domain.Tests/Channels/InboxTests.cs
git commit -m "feat(inbox): store Pancake page connection status

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 2: PancakeWebhookParser

**Files:**
- Create: `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeWebhookParser.cs`
- Modify: `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeChannelAdapter.cs` (method `ParseAsync` nhánh messaging; xóa `ParseMessagingWebhook`, `PlatformFromPageId` và các record `PancakeMessagingWebhook`, `PancakeMessagingData`, `PancakeWebhookConversation`, `PancakeWebhookMessage`, `PancakeWebhookParty`, `PancakeWebhookPost`)
- Test: `tests/Clawbot.Infrastructure.Tests/Channels/Pancake/PancakeWebhookParserTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record PancakeWebhookEnvelope(string EventType, string? PageId, DateTimeOffset? Timestamp, string? ConnectStatus, ChannelMessage? Message)`
  - `public static PancakeWebhookEnvelope? PancakeWebhookParser.ParseEnvelope(string rawBody)` — `null` khi JSON hỏng hoặc thiếu `event_type`. `EventType` đã lowercase.
  - `public static string PancakeWebhookParser.PlatformFromPageId(string pageId)`
  - Metadata của `ChannelMessage`: `event_type`, `external_message_id`, `page_id`, `sender_id`, `sender_name`, `content_type`, `is_owner` (khi sender = page), `conversation_name`, `from_id`, `attachment_url` (document/audio/video).

- [ ] **Step 1: Write the failing tests** — tạo `PancakeWebhookParserTests.cs`:

```csharp
using Clawbot.Infrastructure.Channels.Pancake;
using FluentAssertions;

namespace Clawbot.Infrastructure.Tests.Channels.Pancake;

public sealed class PancakeWebhookParserTests
{
    // Dựng payload bằng tham số (không Replace chuỗi nhiều dòng: CRLF trên Windows làm vỡ test).
    private static string Messaging(
        string text = "alo shop",
        string messageType = "INBOX",
        string post = "null",
        string senderId = "222",
        string senderName = "Khach A",
        string attachments = "[]") => $$"""
    {
      "page_id": "pzl_111",
      "event_type": "messaging",
      "data": {
        "conversation": { "id": "pzl_111_222", "type": "INBOX", "from": { "id": "222", "name": "Khach A" }, "read_watermarks": null },
        "message": {
          "id": "m_1", "conversation_id": "pzl_111_222", "page_id": "pzl_111",
          "message": "{{text}}", "original_message": "{{text}}", "type": "{{messageType}}",
          "inserted_at": "2024-12-25T11:06:07.000000",
          "from": { "id": "{{senderId}}", "name": "{{senderName}}" },
          "attachments": {{attachments}}
        },
        "post": {{post}}
      }
    }
    """;

    [Fact]
    public void Messaging_Inbox_MapsChannelMessage()
    {
        var env = PancakeWebhookParser.ParseEnvelope(Messaging());

        env.Should().NotBeNull();
        env!.EventType.Should().Be("messaging");
        env.PageId.Should().Be("pzl_111");
        var msg = env.Message!;
        msg.Channel.Should().Be("zalo");
        msg.ExternalThreadId.Should().Be("pzl_111:pzl_111_222");
        msg.ExternalUserId.Should().Be("222");
        msg.Text.Should().Be("alo shop");
        msg.MessageType.Should().Be("text");
        msg.ParentPostId.Should().BeNull();
        msg.SentAt.Should().Be(new DateTimeOffset(2024, 12, 25, 11, 6, 7, TimeSpan.Zero));
        msg.Metadata["external_message_id"].Should().Be("m_1");
        msg.Metadata["page_id"].Should().Be("pzl_111");
        msg.Metadata["sender_name"].Should().Be("Khach A");
        msg.Metadata["conversation_name"].Should().Be("Khach A");
        msg.Metadata["from_id"].Should().Be("222");
        msg.Metadata["content_type"].Should().Be("text");
        msg.Metadata.Should().NotContainKey("is_owner");
    }

    [Fact]
    public void Messaging_TypeDecidedByMessageType_NotPostPresence()
    {
        // Ví dụ trong docs: conversation.type INBOX nhưng post có dữ liệu — vẫn là tin inbox.
        var body = Messaging(post: """{ "id": "post_9", "type": "COMMENT" }""");

        var msg = PancakeWebhookParser.ParseEnvelope(body)!.Message!;

        msg.MessageType.Should().Be("text");
        msg.ParentPostId.Should().BeNull();
    }

    [Fact]
    public void Messaging_Comment_SetsParentPost()
    {
        var body = Messaging(messageType: "COMMENT", post: """{ "id": "post_9" }""");

        var msg = PancakeWebhookParser.ParseEnvelope(body)!.Message!;

        msg.MessageType.Should().Be("comment");
        msg.ParentPostId.Should().Be("post_9");
    }

    [Fact]
    public void Messaging_PageEcho_MarksOwner()
    {
        var msg = PancakeWebhookParser.ParseEnvelope(Messaging(senderId: "pzl_111", senderName: "Shop"))!.Message!;

        msg.Metadata["is_owner"].Should().Be("true");
        msg.Metadata["conversation_name"].Should().Be("Khach A");
    }

    [Fact]
    public void Messaging_PhotoOnly_UsesAttachment()
    {
        var body = Messaging(text: "", attachments: """[ { "type": "photo", "url": "https://cdn.example/p.jpg" } ]""");

        var msg = PancakeWebhookParser.ParseEnvelope(body)!.Message!;

        msg.Text.Should().BeEmpty();
        msg.Metadata["attachment_url"].Should().Be("https://cdn.example/p.jpg");
        msg.Metadata["content_type"].Should().Be("photo");
    }

    [Fact]
    public void Messaging_NoTextNoAttachment_HasNoMessage() =>
        PancakeWebhookParser.ParseEnvelope(Messaging(text: ""))!.Message.Should().BeNull();

    [Fact]
    public void ConnectStatus_Parsed()
    {
        const string body = """
        { "event_type": "connect_status", "page_id": "100", "request_id": "r1", "timestamp": 1784255157,
          "data": { "connect_status": "disconnected", "page_id": "100" } }
        """;

        var env = PancakeWebhookParser.ParseEnvelope(body)!;

        env.EventType.Should().Be("connect_status");
        env.PageId.Should().Be("100");
        env.ConnectStatus.Should().Be("disconnected");
        env.Timestamp.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1784255157));
        env.Message.Should().BeNull();
    }

    [Fact]
    public void Subscription_WithoutPageId_Parsed()
    {
        var env = PancakeWebhookParser.ParseEnvelope("""{ "event_type": "subscription", "data": { "subscription": { "id": "X" } } }""")!;

        env.EventType.Should().Be("subscription");
        env.PageId.Should().BeNull();
    }

    [Fact]
    public void Conversation_ReadWatermarksArray_DoesNotBreakParsing()
    {
        const string body = """
        { "event_type": "conversation", "page_id": "100", "timestamp": 1,
          "data": { "conversation": { "id": "100_2", "read_watermarks": [ { "psid": "2" } ], "tags": [2,3] } } }
        """;

        PancakeWebhookParser.ParseEnvelope(body)!.EventType.Should().Be("conversation");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "page_id": "1" }""")]
    public void Invalid_ReturnsNull(string body) =>
        PancakeWebhookParser.ParseEnvelope(body).Should().BeNull();

    [Theory]
    [InlineData("pzl_1", "zalo")]
    [InlineData("tt_1", "tiktok")]
    [InlineData("ttm_-000abc", "tiktok")]
    [InlineData("ig_1", "instagram")]
    [InlineData("102816772637000", "facebook")]
    public void PlatformFromPageId_Maps(string pageId, string expected) =>
        PancakeWebhookParser.PlatformFromPageId(pageId).Should().Be(expected);
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Clawbot.Infrastructure.Tests --filter "FullyQualifiedName~PancakeWebhookParserTests"`
Expected: build FAIL — `The type or namespace name 'PancakeWebhookParser' could not be found`.

- [ ] **Step 3: Implement** — tạo `PancakeWebhookParser.cs`:

```csharp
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
        var name = ReadString(att, "name");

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
        [property: JsonPropertyName("message")] Message? Message,
        [property: JsonPropertyName("post")] Post? Post,
        [property: JsonPropertyName("connect_status")] string? ConnectStatus,
        [property: JsonPropertyName("page_id")] string? PageId);

    private sealed record Conversation(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("post_id")] string? PostId,
        [property: JsonPropertyName("from")] Party? From);

    private sealed record Message(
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
```

Trong `PancakeChannelAdapter.ParseAsync`, thay dòng `return Task.FromResult<IReadOnlyList<ChannelMessage>>(ParseMessagingWebhook(rawBody));` bằng:

```csharp
            return Task.FromResult<IReadOnlyList<ChannelMessage>>(
                PancakeWebhookParser.ParseEnvelope(rawBody)?.Message is { } webhookMessage
                    ? [webhookMessage]
                    : Array.Empty<ChannelMessage>());
```

Xóa method `ParseMessagingWebhook`, method `PlatformFromPageId` và 6 record liệt kê ở **Files**. Mọi chỗ khác trong adapter đang gọi `PlatformFromPageId(` → đổi thành `PancakeWebhookParser.PlatformFromPageId(`.

- [ ] **Step 4: Run tests**

Run: `dotnet test tests/Clawbot.Infrastructure.Tests --filter "FullyQualifiedName~PancakeWebhookParserTests"` → PASS.
Run: `dotnet test tests/Clawbot.SharedKernel.Tests --filter "FullyQualifiedName~ChannelAdapterContractTests"` → PASS (adapter vẫn parse được webhook messaging).

- [ ] **Step 5: Commit**

```bash
git add src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeWebhookParser.cs src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeChannelAdapter.cs tests/Clawbot.Infrastructure.Tests/Channels/Pancake/PancakeWebhookParserTests.cs
git commit -m "feat(pancake): parse all webhook event envelopes, map attachments, fix ttm_ platform

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 3: PancakeWebhookOptions + PancakeWebhookGuard

- [ ] Add RED/GREEN tests: nonempty invalid IP configuration and negative proxy count fail options validation; a truly empty allowlist alone disables IP checks.


**Files:**
- Create: `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeWebhookOptions.cs`
- Create: `src/api/Clawbot.Api/Endpoints/PancakeWebhookGuard.cs`
- Test: `tests/Clawbot.Api.Tests/Endpoints/PancakeWebhookGuardTests.cs`

**Interfaces:**
- Produces:
  - `PancakeWebhookOptions { const string SectionName = "Pancake:Webhook"; const int MinTokenLength = 32; string Token; string AllowedIps = "203.171.22.6"; int TrustedProxyCount = 2; }`
  - `static bool PancakeWebhookGuard.IsAuthorized(string? routeToken, HttpContext ctx, PancakeWebhookOptions options)`
  - `static IPAddress? PancakeWebhookGuard.ResolveClientIp(HttpContext ctx, int trustedProxyCount)`

- [ ] **Step 1: Write the failing tests**

```csharp
using System.Net;
using Clawbot.Api.Endpoints;
using Clawbot.Infrastructure.Channels.Pancake;
using FluentAssertions;
using Microsoft.AspNetCore.Http;

namespace Clawbot.Api.Tests.Endpoints;

public sealed class PancakeWebhookGuardTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";

    private static PancakeWebhookOptions Options(string allowedIps = "203.171.22.6", int proxies = 2, string token = Token) =>
        new() { Token = token, AllowedIps = allowedIps, TrustedProxyCount = proxies };

    private static DefaultHttpContext Ctx(string? xff = null, string? remote = null)
    {
        var ctx = new DefaultHttpContext();
        if (xff is not null) ctx.Request.Headers["X-Forwarded-For"] = xff;
        if (remote is not null) ctx.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        return ctx;
    }

    [Fact]
    public void ValidTokenAndIp_Authorized() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx("203.171.22.6, 172.18.0.5"), Options()).Should().BeTrue();

    [Fact]
    public void SpoofedLeftmostEntry_UsesTrustedPosition() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx("203.171.22.6, 1.2.3.4, 172.18.0.5"), Options()).Should().BeFalse();

    [Fact]
    public void WrongToken_Rejected() =>
        PancakeWebhookGuard.IsAuthorized(Token + "x", Ctx("203.171.22.6, 172.18.0.5"), Options()).Should().BeFalse();

    [Fact]
    public void ShortConfiguredToken_RejectsEverything() =>
        PancakeWebhookGuard.IsAuthorized("short", Ctx("203.171.22.6, 172.18.0.5"), Options(token: "short")).Should().BeFalse();

    [Fact]
    public void MissingForwardedEntries_Rejected() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx("203.171.22.6"), Options()).Should().BeFalse();

    [Fact]
    public void EmptyAllowList_DisablesIpCheck() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx(), Options(allowedIps: "")).Should().BeTrue();

    [Fact]
    public void ZeroProxies_UsesRemoteAddress() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx(remote: "::ffff:203.171.22.6"), Options(proxies: 0)).Should().BeTrue();
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~PancakeWebhookGuardTests"`
Expected: build FAIL — `PancakeWebhookGuard` not found.

- [ ] **Step 3: Implement** — `PancakeWebhookOptions.cs`:

```csharp
namespace Clawbot.Infrastructure.Channels.Pancake;

// Một URL webhook cho mọi tài khoản Pancake: /webhooks/pancake/{Token}. Pancake không ký HMAC,
// nên bảo vệ bằng token trên path + allowlist IP nguồn (developer.pancake.biz/webhook).
public sealed class PancakeWebhookOptions
{
    public const string SectionName = "Pancake:Webhook";
    public const int MinTokenLength = 32;

    public string Token { get; set; } = string.Empty;

    // Phân cách dấu phẩy. Chuỗi rỗng = tắt kiểm tra IP (dùng khi Pancake đổi IP).
    public string AllowedIps { get; set; } = "203.171.22.6";

    // Số proxy giữa Pancake và API (nginx + Gateway = 2). 0 = đọc thẳng RemoteIpAddress.
    public int TrustedProxyCount { get; set; } = 2;
}
```

`PancakeWebhookGuard.cs`:

```csharp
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
        if (options.Token.Length < PancakeWebhookOptions.MinTokenLength || string.IsNullOrEmpty(routeToken))
            return false;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(routeToken), Encoding.UTF8.GetBytes(options.Token)))
            return false;

        var allowed = options.AllowedIps
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => IPAddress.TryParse(s, out var ip) ? Normalize(ip) : null)
            .OfType<IPAddress>()
            .ToHashSet();
        if (string.IsNullOrWhiteSpace(options.AllowedIps)) return true;
        var configured = options.AllowedIps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (configured.Length == 0 || configured.Any(s => !IPAddress.TryParse(s, out _))) return false;
        if (allowed.Count == 0 || options.TrustedProxyCount < 0) return false;

        var client = ResolveClientIp(ctx, options.TrustedProxyCount);
        return client is not null && allowed.Contains(client);
    }

    // nginx nối IP thật vào X-Forwarded-For, Gateway nối IP nginx: client = phần tử thứ (len - N).
    // Các phần tử bên trái do bên gửi tự đặt, không tin.
    public static IPAddress? ResolveClientIp(HttpContext ctx, int trustedProxyCount)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (trustedProxyCount < 0) return null;
        if (trustedProxyCount == 0)
            return ctx.Connection.RemoteIpAddress is { } remote ? Normalize(remote) : null;

        var entries = ctx.Request.Headers["X-Forwarded-For"].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length < trustedProxyCount) return null;
        return IPAddress.TryParse(entries[entries.Length - trustedProxyCount], out var ip) ? Normalize(ip) : null;
    }

    private static IPAddress Normalize(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
}
```

- [ ] **Step 4: Run tests** — `dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~PancakeWebhookGuardTests"` → PASS (7 test).

- [ ] **Step 5: Commit**

```bash
git add src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeWebhookOptions.cs src/api/Clawbot.Api/Endpoints/PancakeWebhookGuard.cs tests/Clawbot.Api.Tests/Endpoints/PancakeWebhookGuardTests.cs
git commit -m "feat(pancake): webhook token + source IP guard

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 4: PancakeWebhookHandler (publish lên RabbitMQ)

Handler awaits IBus.Publish directly for each tenant. No SQL outbox and no SaveChangesAsync for messaging. Existing consumer handles persistence, retry and AI; recurring CommentAutoReplyJob handles comments.

**Files:**
- Create: `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeWebhookHandler.cs`
- Modify: `src/shared/Clawbot.Infrastructure/DependencyInjection.cs` (đăng ký handler, cạnh `services.AddScoped<IChannelMessageIngestor, ChannelMessageIngestor>();`)
- Modify: `src/shared/Clawbot.Infrastructure/Messaging/ChannelInboundMessageConsumer.cs:11` (comment nguồn publish)
- Test: `tests/Clawbot.Api.Tests/Integration/PancakeWebhookHandlerTests.cs`

**Interfaces:**
- Consumes: `PancakeWebhookParser.ParseEnvelope` (Task 2), `Inbox.ApplyConnectionStatus` (Task 1), `MassTransit.IBus`, `ChannelInboundMessageReceived(Guid TenantId, ChannelMessage Message)` (`Clawbot.SharedKernel.Channels`), `IClock.UtcNow`.
- Produces: `public interface IPancakeWebhookHandler { Task HandleAsync(string rawBody, CancellationToken ct); }` (scoped); `PancakeWebhookHandler(AppDbContext db, IBus publisher, IClock clock, ILogger<PancakeWebhookHandler> logger)`.

- [ ] **Step 1: Write the failing tests** — dùng DB thật của `ApiTestFactory` (tìm inbox) + `IBus` giả (NSubstitute) để assert đúng message được publish, không phụ thuộc broker. `PancakeWebhookHandlerTests.cs`:

```csharp
using Clawbot.Domain.Channels;
using Clawbot.Domain.Tenants;
using Clawbot.Infrastructure.Channels.Pancake;
using Clawbot.Infrastructure.Persistence;
using Clawbot.SharedKernel.Channels;
using Clawbot.SharedKernel.Time;
using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Clawbot.Api.Tests.Integration;

public sealed class PancakeWebhookHandlerTests : IClassFixture<ApiTestFactory>
{
    private readonly ApiTestFactory _factory;

    public PancakeWebhookHandlerTests(ApiTestFactory factory) => _factory = factory;

    private async Task<Guid> SeedTenantWithInboxAsync(string pageId, string platform = "zalo")
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = Tenant.Create($"pwh-{Guid.NewGuid():N}"[..20], "Pancake WH", "free", DateTimeOffset.UtcNow);
        db.Tenants.Add(tenant);
        db.Inboxes.Add(Inbox.Create(tenant.Id, "Page", platform, pageId));
        await db.SaveChangesAsync();
        return tenant.Id;
    }

    private static string Messaging(string pageId, string messageId) => $$"""
    { "page_id": "{{pageId}}", "event_type": "messaging",
      "data": {
        "conversation": { "id": "{{pageId}}_c1", "type": "INBOX", "from": { "id": "cust1", "name": "Khach" } },
        "message": { "id": "{{messageId}}", "conversation_id": "{{pageId}}_c1", "page_id": "{{pageId}}",
                     "message": "xin chao", "type": "INBOX", "inserted_at": "2026-12-04T01:00:00",
                     "from": { "id": "cust1", "name": "Khach" }, "attachments": [] },
        "post": null } }
    """;

    private async Task<IBus> HandleAsync(string body)
    {
        var publisher = Substitute.For<IBus>();
        using var scope = _factory.Services.CreateScope();
        var handler = new PancakeWebhookHandler(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            publisher,
            scope.ServiceProvider.GetRequiredService<IClock>(),
            NullLogger<PancakeWebhookHandler>.Instance);
        await handler.HandleAsync(body, CancellationToken.None);
        return publisher;
    }

    [Fact]
    public async Task Messaging_SharedPage_PublishesOncePerTenant()
    {
        var pageId = $"pzl_{Guid.NewGuid():N}";
        var tenantA = await SeedTenantWithInboxAsync(pageId);
        var tenantB = await SeedTenantWithInboxAsync(pageId);

        var publisher = await HandleAsync(Messaging(pageId, "m_1"));

        await publisher.Received(1).Publish(
            Arg.Is<ChannelInboundMessageReceived>(m => m.TenantId == tenantA && m.Message.Metadata["external_message_id"] == "m_1"),
            Arg.Any<CancellationToken>());
        await publisher.Received(1).Publish(
            Arg.Is<ChannelInboundMessageReceived>(m => m.TenantId == tenantB),
            Arg.Any<CancellationToken>());
        await publisher.Received(2).Publish(Arg.Any<ChannelInboundMessageReceived>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Messaging_ChannelTakenFromInboxPlatform()
    {
        var pageId = $"ttm_-{Guid.NewGuid():N}";
        var tenant = await SeedTenantWithInboxAsync(pageId, platform: "tiktok");

        var publisher = await HandleAsync(Messaging(pageId, "m_2"));

        await publisher.Received(1).Publish(
            Arg.Is<ChannelInboundMessageReceived>(m => m.TenantId == tenant
                && m.Message.Channel == "tiktok"
                && m.Message.ExternalThreadId == $"{pageId}:{pageId}_c1"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Messaging_UnknownPage_PublishesNothing()
    {
        var publisher = await HandleAsync(Messaging($"pzl_unknown_{Guid.NewGuid():N}", "m_3"));

        await publisher.DidNotReceive().Publish(Arg.Any<ChannelInboundMessageReceived>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConnectStatus_UpdatesEveryMatchingInbox_WithoutPublishing()
    {
        var pageId = $"{Random.Shared.NextInt64(100000000000, 999999999999)}";
        var tenantA = await SeedTenantWithInboxAsync(pageId, platform: "facebook");
        var tenantB = await SeedTenantWithInboxAsync(pageId, platform: "facebook");

        var publisher = await HandleAsync($$"""
        { "event_type": "connect_status", "page_id": "{{pageId}}", "timestamp": 1784255157,
          "data": { "connect_status": "disconnected", "page_id": "{{pageId}}" } }
        """);

        await publisher.DidNotReceive().Publish(Arg.Any<ChannelInboundMessageReceived>(), Arg.Any<CancellationToken>());
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var inboxes = await db.Inboxes.IgnoreQueryFilters().Where(i => i.ExternalPageId == pageId).ToListAsync();
        inboxes.Should().HaveCount(2).And.OnlyContain(i => i.ConnectionStatus == "disconnected");
        inboxes.Select(i => i.TenantId).Should().BeEquivalentTo(new[] { tenantA, tenantB });
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "event_type": "post", "page_id": "1", "data": { "post": { "id": "p" } } }""")]
    [InlineData("""{ "event_type": "subscription", "data": { "subscription": { "id": "X" } } }""")]
    public async Task OtherPayloads_PublishNothing(string body)
    {
        var publisher = await HandleAsync(body);

        await publisher.DidNotReceive().Publish(Arg.Any<ChannelInboundMessageReceived>(), Arg.Any<CancellationToken>());
    }
}
```

Nếu `tests/Clawbot.Api.Tests/Clawbot.Api.Tests.csproj` chưa tham chiếu `NSubstitute`, thêm `<PackageReference Include="NSubstitute" />` (version quản lý ở `Directory.Packages.props`, đã có `5.1.0`).

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~PancakeWebhookHandlerTests"`
Expected: build FAIL — `PancakeWebhookHandler` not found.

- [ ] **Step 3: Implement** — `PancakeWebhookHandler.cs`:

```csharp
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

    public async Task HandleAsync(string rawBody, CancellationToken ct)
    {
        var envelope = PancakeWebhookParser.ParseEnvelope(rawBody);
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

        var targets = await db.Inboxes
            .IgnoreQueryFilters()
            .Where(i => i.ExternalPageId == envelope.PageId && i.IsActive && i.DeletedAt == null)
            .Select(i => new Target(i.Id, i.TenantId, i.Platform))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (targets.Count == 0)
        {
            LogUnknownPage(logger, envelope.PageId, envelope.EventType);
            return;
        }

        if (envelope.EventType == "connect_status")
        {
            ApplyConnectStatus(envelope, await LoadInboxesAsync(targets, ct).ConfigureAwait(false));
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        else if (envelope.Message is { } message)
            await PublishPerTenantAsync(message, targets, ct).ConfigureAwait(false);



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
                logger.LogError(ex, "Pancake direct publish failed for tenant {TenantId}, message {ExternalMessageId}",
                    target.TenantId, message.Metadata.GetValueOrDefault("external_message_id"));
            }
        }
    }

    private async Task<List<Clawbot.Domain.Channels.Inbox>> LoadInboxesAsync(IReadOnlyList<Target> targets, CancellationToken ct)
    {
        var ids = targets.Select(t => t.InboxId).ToList();
        return await db.Inboxes.IgnoreQueryFilters().Where(i => ids.Contains(i.Id)).ToListAsync(ct).ConfigureAwait(false);
    }

    private void ApplyConnectStatus(PancakeWebhookEnvelope envelope, List<Clawbot.Domain.Channels.Inbox> inboxes)
    {
        if (envelope.ConnectStatus is not ("connected" or "disconnected"))
        {
            LogIgnored(logger, $"connect_status:{envelope.ConnectStatus}");
            return;
        }
        var at = envelope.Timestamp ?? clock.UtcNow;
        foreach (var inbox in inboxes)
        {
            if (envelope.Timestamp is null && inbox.ConnectionStatusAt is not null) continue;
            if (inbox.ApplyConnectionStatus(envelope.ConnectStatus, at))
                LogConnectionStatus(logger, inbox.Id, envelope.ConnectStatus);
        }
    }

    [LoggerMessage(EventId = 9130, Level = LogLevel.Warning, Message = "Pancake webhook body could not be parsed")]
    private static partial void LogUnparseable(ILogger logger);

    [LoggerMessage(EventId = 9131, Level = LogLevel.Information, Message = "Pancake webhook event {EventType} ignored")]
    private static partial void LogIgnored(ILogger logger, string eventType);

    [LoggerMessage(EventId = 9132, Level = LogLevel.Warning,
        Message = "Pancake webhook from page {PageId} ({EventType}) has no active inbox; connect the page in ClawBot to receive it")]
    private static partial void LogUnknownPage(ILogger logger, string pageId, string eventType);

    [LoggerMessage(EventId = 9135, Level = LogLevel.Information, Message = "Inbox {InboxId} connection status set to {Status}")]
    private static partial void LogConnectionStatus(ILogger logger, Guid inboxId, string status);
}
```

Kiểm tra `IClock.UtcNow` trả `DateTimeOffset` (`src/shared/Clawbot.SharedKernel/Time/IClock.cs`); tên khác thì dùng đúng tên. Kiểm tra EventId trống: `grep -rn "EventId = 913" src` — trùng thì chọn dải trống.

Trong `DependencyInjection.cs`, dưới `services.AddScoped<IChannelMessageIngestor, ChannelMessageIngestor>();`:

```csharp
        services.AddScoped<Channels.Pancake.IPancakeWebhookHandler, Channels.Pancake.PancakeWebhookHandler>();
```

Trong `ChannelInboundMessageConsumer.cs` dòng 11, đổi comment thành:
`// Ingests channel messages published by the Pancake webhook (PancakeWebhookHandler) and the Meta page webhook.`

- [ ] **Step 4: Run tests**

Run: `dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~PancakeWebhookHandlerTests"` → PASS (7 test).

- [ ] **Step 5: Commit**

```bash
git add src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeWebhookHandler.cs src/shared/Clawbot.Infrastructure/DependencyInjection.cs src/shared/Clawbot.Infrastructure/Messaging/ChannelInboundMessageConsumer.cs tests/Clawbot.Api.Tests/Integration/PancakeWebhookHandlerTests.cs tests/Clawbot.Api.Tests/Clawbot.Api.Tests.csproj
git commit -m "feat(pancake): route webhook by page_id across tenants and publish to RabbitMQ

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 5: Endpoint `/webhooks/pancake/{token}`

- [ ] Add RED/GREEN tests: Content-Length and chunked body above 1 MiB return 413 before unbounded buffering; request read uses server timeout/cancellation.


**Files:**
- Rewrite: `src/api/Clawbot.Api/Endpoints/WebhookEndpoints.cs`
- Modify: `src/api/Clawbot.Api/Program.cs` (bind options, gần dòng 236)
- Modify: `tests/Clawbot.Api.Tests/Integration/ApiTestFactory.cs:49-65` (cấu hình test)
- Rewrite: `tests/Clawbot.Api.Tests/Integration/WebhookEndpointsTests.cs`

**Interfaces:**
- Consumes: `PancakeWebhookGuard.IsAuthorized` (Task 3), `IPancakeWebhookHandler.HandleAsync` (Task 4), `PancakeWebhookOptions` (Task 3).

- [ ] **Step 1: Cấu hình test** — trong `ApiTestFactory` thêm vào `AddInMemoryCollection`:

```csharp
                ["Pancake:Webhook:Token"] = PancakeWebhookToken,
                ["Pancake:Webhook:AllowedIps"] = "203.171.22.6",
                ["Pancake:Webhook:TrustedProxyCount"] = "1",
```

và hằng trong class: `public const string PancakeWebhookToken = "test-pancake-webhook-token-0123456789abcdef";`

- [ ] **Step 2: Write the failing tests** — thay toàn bộ `WebhookEndpointsTests.cs`:

```csharp
using System.Net;
using System.Text;
using Clawbot.Domain.Channels;
using Clawbot.Domain.Tenants;
using Clawbot.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Clawbot.Api.Tests.Integration;

/// <summary>
/// POST|GET /webhooks/pancake/{token}: một URL cho mọi tài khoản Pancake. Pancake không ký HMAC;
/// xác thực = token trên path + IP nguồn (test: TrustedProxyCount=1 nên IP client = phần tử cuối X-Forwarded-For).
/// Qua xác thực luôn 200; sai → 404.
/// </summary>
public sealed class WebhookEndpointsTests : IClassFixture<ApiTestFactory>
{
    private const string PancakeIp = "203.171.22.6";
    private readonly ApiTestFactory _factory;

    public WebhookEndpointsTests(ApiTestFactory factory) => _factory = factory;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string token, string? body = null, string ip = PancakeIp)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(method, $"/webhooks/pancake/{token}");
        request.Headers.Add("X-Forwarded-For", ip);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task WrongToken_Returns404() =>
        (await SendAsync(HttpMethod.Post, "wrong-token-wrong-token-wrong-token-xx", "{}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

    [Fact]
    public async Task WrongIp_Returns404() =>
        (await SendAsync(HttpMethod.Post, ApiTestFactory.PancakeWebhookToken, "{}", ip: "1.2.3.4")).StatusCode.Should().Be(HttpStatusCode.NotFound);

    [Fact]
    public async Task VerifyGet_Returns200() =>
        (await SendAsync(HttpMethod.Get, ApiTestFactory.PancakeWebhookToken)).StatusCode.Should().Be(HttpStatusCode.OK);

    [Fact]
    public async Task MalformedBody_Returns200() =>
        (await SendAsync(HttpMethod.Post, ApiTestFactory.PancakeWebhookToken, "not json")).StatusCode.Should().Be(HttpStatusCode.OK);

    [Fact]
    // ApiTestFactory chạy passive: consumer không ingest, nên chỉ kiểm 200 (định tuyến/publish đã test ở PancakeWebhookHandlerTests).
    public async Task Messaging_KnownPage_Returns200()
    {
        var pageId = $"pzl_{Guid.NewGuid():N}";
        var msgId = $"m_{Guid.NewGuid():N}";
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenant = Tenant.Create($"wh-{Guid.NewGuid():N}"[..20], "WH", "free", DateTimeOffset.UtcNow);
            db.Tenants.Add(tenant);
            db.Inboxes.Add(Inbox.Create(tenant.Id, "Page", "zalo", pageId));
            await db.SaveChangesAsync();
        }
        var body = $$"""
        { "page_id": "{{pageId}}", "event_type": "messaging",
          "data": { "conversation": { "id": "{{pageId}}_c", "type": "INBOX", "from": { "id": "u", "name": "K" } },
                    "message": { "id": "{{msgId}}", "message": "hi", "type": "INBOX", "inserted_at": "2026-12-04T01:00:00",
                                 "from": { "id": "u", "name": "K" }, "attachments": [] }, "post": null } }
        """;

        var response = await SendAsync(HttpMethod.Post, ApiTestFactory.PancakeWebhookToken, body);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OldTenantSlugRouteWithSignature_IsGone()
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/webhooks/pancake/some-tenant", content);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
```

- [ ] **Step 3: Run to verify fail** — `dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~WebhookEndpointsTests"` → FAIL (route cũ trả 401/404 khác kỳ vọng, GET 405).

- [ ] **Step 4: Rewrite endpoint** — thay toàn bộ `WebhookEndpoints.cs`:

```csharp
using Clawbot.Infrastructure.Channels.Pancake;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Clawbot.Api.Endpoints;

public static partial class WebhookEndpoints
{
    [LoggerMessage(EventId = 3001, Level = LogLevel.Warning,
        Message = "Pancake webhook rejected (token or source IP) from {Ip}")]
    private static partial void LogRejected(ILogger logger, string ip);

    public static IEndpointRouteBuilder MapWebhooks(this IEndpointRouteBuilder app)
    {
        // Một URL cho mọi tài khoản Pancake. Pancake chỉ chấp nhận 200 và tự tắt webhook khi lỗi nhiều,
        // nên qua xác thực là luôn 200; nhận cả GET cho nút "Verify and Save".
        app.MapMethods("/webhooks/pancake/{token}", [HttpMethods.Get, HttpMethods.Post], async (
            string token,
            HttpRequest req,
            IOptionsSnapshot<PancakeWebhookOptions> options,
            IPancakeWebhookHandler handler,
            ILoggerFactory loggerFactory) =>
        {
            if (!PancakeWebhookGuard.IsAuthorized(token, req.HttpContext, options.Value))
            {
                var ip = PancakeWebhookGuard.ResolveClientIp(req.HttpContext, options.Value.TrustedProxyCount)?.ToString() ?? "unknown";
                LogRejected(loggerFactory.CreateLogger("WebhookEndpoints"), ip);
                return Results.NotFound();
            }

            if (HttpMethods.IsPost(req.Method))
            {
                using var reader = new StreamReader(req.Body);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                // Không dùng RequestAborted: Pancake timeout giữa chừng không được bỏ dở các tenant còn lại.
                await handler.HandleAsync(body, CancellationToken.None).ConfigureAwait(false);
            }

            return Results.Ok();
        })
        .AllowAnonymous()
        // Mọi webhook đi qua Gateway nên RemoteIpAddress dùng chung → rate limit theo IP sẽ chặn nhầm. Bảo vệ bằng token + IP.
        .DisableRateLimiting();

        return app;
    }
}
```

Trong `Program.cs`, cạnh `builder.Services.Configure<DemoOptions>(...)` thêm:

```csharp
builder.Services.Configure<Clawbot.Infrastructure.Channels.Pancake.PancakeWebhookOptions>(
    builder.Configuration.GetSection(Clawbot.Infrastructure.Channels.Pancake.PancakeWebhookOptions.SectionName));
```

Nếu handler ném lỗi bất ngờ (ngoài phần đã catch trong handler, ví dụ DB chết khi tìm inbox), `GlobalExceptionHandler` sẽ trả 500. Bọc lời gọi `handler.HandleAsync` trong `try { ... } catch (Exception ex) when (ex is not OperationCanceledException) { log error EventId 3002 "Pancake webhook processing failed"; }` để vẫn trả 200 đúng quyết định D6. Thêm `[LoggerMessage(EventId = 3002, Level = LogLevel.Error, Message = "Pancake webhook processing failed")] private static partial void LogProcessingFailed(ILogger logger, Exception ex);`.

- [ ] **Step 5: Run tests** — `dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~WebhookEndpointsTests"` → PASS (6 test).

- [ ] **Step 6: Commit**

```bash
git add src/api/Clawbot.Api/Endpoints/WebhookEndpoints.cs src/api/Clawbot.Api/Program.cs tests/Clawbot.Api.Tests/Integration/ApiTestFactory.cs tests/Clawbot.Api.Tests/Integration/WebhookEndpointsTests.cs
git commit -m "feat(api): single Pancake webhook URL authenticated by token and source IP

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 6: Gateway, nginx, deploy wiring

- [ ] Verify external clients cannot bypass nginx/Gateway to API; spoofed XFF fails. Verify nginx/Gateway/API/tracing redact the token path.


**Files:**
- Modify: `src/gateway/Clawbot.Gateway/appsettings.json` (route `pancake-webhook`, xóa `Gateway.Pancake`)
- Delete: `src/gateway/Clawbot.Gateway/Middleware/PancakeHmacMiddleware.cs`
- Modify: `src/gateway/Clawbot.Gateway/Program.cs` (bỏ `UseMiddleware<PancakeHmacMiddleware>()`, sửa comment thứ tự)
- Modify: `src/gateway/Clawbot.Gateway/Configuration/*.cs` (xóa `PancakeOptions` + property `Pancake`)
- Modify: `src/gateway/Clawbot.Gateway/appsettings.Production.json` (nếu có `Pancake`)
- Modify: `deploy/nginx/clawbot.conf:50-61`
- Modify: `deploy/docker-compose.production.yml:218`, `deploy/docker-compose.yml:171`
- Modify: `.env.example`, `deploy/.env.production.example`
- Rewrite: `deploy/pancake-webhook-replay.ps1`
- Delete: `deploy/pancake-webhook-subscribe.ps1` (Pancake cấu hình URL qua UI, không có API subscribe)

- [ ] **Step 1: Gateway route** — trong `appsettings.json` thay route `pancake-webhook`:

```json
      "pancake-webhook": {
        "ClusterId": "backend",
        "Match": { "Path": "/webhooks/pancake/{**catch-all}" },
        "AuthorizationPolicy": "anonymous",
        "Transforms": [ { "X-Forwarded": "Append" } ]
      },
```

Xóa khối `"Pancake": { "WebhookSecret": ... }` trong `Gateway`. Xóa `PancakeHmacMiddleware.cs`, dòng `app.UseMiddleware<PancakeHmacMiddleware>();` và comment `// 2. HMAC validation middleware`, đổi comment thứ tự thành `// Order matters: TraceId -> RateLimiter -> Auth -> ReverseProxy`. Xóa class `PancakeOptions` và property `Pancake` trong `GatewayOptions`. `grep -rn "PancakeHmac\|WebhookSecret\|RequiresHmac" src/gateway` → không còn kết quả.

- [ ] **Step 2: Build gateway** — `dotnet build src/gateway/Clawbot.Gateway -warnaserror` → 0 error.

- [ ] **Step 3: nginx** — sửa location:

```nginx
    location ~ ^/(api|auth|webhook|webhooks/meta|webhooks/pancake)/ {
```

Xóa dòng `proxy_set_header X-Pancake-Signature $http_x_pancake_signature;`. Giữ `proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;`.

Kiểm tra cú pháp: `docker run --rm -v "$PWD/deploy/nginx/clawbot.conf:/etc/nginx/conf.d/default.conf:ro" nginx:alpine nginx -t` → `syntax is ok` (nếu conf tham chiếu upstream `gateway` không resolve được khi test, ghi nhận lỗi resolve là chấp nhận được; lỗi cú pháp thì không).

- [ ] **Step 4: Compose + env**
  - `docker-compose.production.yml`: xóa dòng `Gateway__Pancake__WebhookSecret: ...`.
  - `docker-compose.yml`: xóa `- Gateway__Pancake__WebhookSecret=${PANCAKE_WEBHOOK_SECRET:-}`; trong service `api` (khối có `PANCAKE_ACCESS_TOKEN` dòng ~175) thêm `- Pancake__Webhook__Token=${PANCAKE_WEBHOOK_TOKEN:-}`.
  - `.env.example`: thay `PANCAKE_WEBHOOK_SECRET=` bằng:

```
# Token trên URL webhook Pancake (>= 32 ký tự ngẫu nhiên). Dán vào Pancake: https://<domain>/webhooks/pancake/<token>
# Sinh: openssl rand -hex 32
PANCAKE_WEBHOOK_TOKEN=
```

  - `deploy/.env.production.example` (runtime env file của api): thêm

```
# Pancake webhook: URL https://<domain>/webhooks/pancake/<Pancake__Webhook__Token>
Pancake__Webhook__Token=
# Pancake__Webhook__AllowedIps=203.171.22.6
# Pancake__Webhook__TrustedProxyCount=2
```

  và xóa mọi `PANCAKE_WEBHOOK_SECRET` còn lại. `grep -rn "PANCAKE_WEBHOOK_SECRET" deploy .env.example` → không còn.

- [ ] **Step 5: Replay script** — viết lại `deploy/pancake-webhook-replay.ps1` (giữ tham số `-DryRun`):

```powershell
<#
.SYNOPSIS
Replays a Pancake webhook payload to the unified ClawBot endpoint.

.DESCRIPTION
POST {CLAWBOT_PUBLIC_BASE_URL}/webhooks/pancake/{PANCAKE_WEBHOOK_TOKEN}.
Pancake does not sign webhooks; the endpoint authenticates by path token and source IP.
Replaying from another machine requires Pancake__Webhook__AllowedIps to include that IP
(or be empty) on the target API.

Required environment variables:
  CLAWBOT_PUBLIC_BASE_URL   Public origin, no trailing slash
  PANCAKE_WEBHOOK_TOKEN     Same value as the API's Pancake__Webhook__Token
  PANCAKE_WEBHOOK_PAYLOAD   JSON string or path to a .json file

.EXAMPLE
  ./deploy/pancake-webhook-replay.ps1 -DryRun
#>
param([switch]$DryRun)
$ErrorActionPreference = "Stop"

function Read-RequiredEnv([string]$name) {
    $value = [Environment]::GetEnvironmentVariable($name)
    if ([string]::IsNullOrWhiteSpace($value)) { throw "$name is required" }
    return $value
}

$baseUrl = (Read-RequiredEnv "CLAWBOT_PUBLIC_BASE_URL").TrimEnd("/")
$token = Read-RequiredEnv "PANCAKE_WEBHOOK_TOKEN"
$payload = Read-RequiredEnv "PANCAKE_WEBHOOK_PAYLOAD"
if (Test-Path -LiteralPath $payload) { $payload = Get-Content -LiteralPath $payload -Raw }
$null = $payload | ConvertFrom-Json   # fail fast on invalid JSON

$url = "$baseUrl/webhooks/pancake/$token"
$masked = "$baseUrl/webhooks/pancake/***"
if ($DryRun) {
    Write-Host "DRY RUN: POST $masked ($($payload.Length) bytes)"
    exit 0
}
$response = Invoke-WebRequest -Method Post -Uri $url -ContentType "application/json" -Body $payload -UseBasicParsing
Write-Host "POST $masked -> $($response.StatusCode)"
```

Xóa `deploy/pancake-webhook-subscribe.ps1`. `grep -rn "pancake-webhook-subscribe" .` → sửa mọi tham chiếu còn lại trong docs (chỉ docs hiện hành; tài liệu lịch sử giữ nguyên).

- [ ] **Step 6: Commit**

```bash
git add -A src/gateway deploy .env.example
git commit -m "chore(deploy): route /webhooks/pancake through nginx and gateway, drop HMAC wiring

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 7: Inbound media persistence and realtime rendering

**Files:** parser from Task 2, `src/shared/Clawbot.Infrastructure/Channels/ChannelMessageIngestor.cs`, existing InboxMessageEvent/DTO contracts if needed, `src/frontend/clawbot-web/src/features/conversations/ConversationsPage.tsx`; tests `tests/Clawbot.Infrastructure.Tests/PancakeWebhookMediaTests.cs`, `src/frontend/clawbot-web/e2e/inbox-webhook-media.spec.ts`.
**Interfaces:** ChannelMessage metadata content_type/attachment_url/attachment_name; InboxMessageEvent.AttachmentUrl; SQL messages stores provider URLs, not media binaries or MinIO object keys. Preserve legacy Content URL fallback.

- [ ] RED: real redacted webhook fixtures for photo/sticker/video/audio/file without text and caption+photo; preserve caption, map first attachment only, log omitted count without URLs. Reject missing external ID, unsafe URL and missing conversation ID.
- [ ] RED: persistence allows media-only content through domain validation and PII redaction; DB and post-commit event retain URL. UI immediately renders caption/media, generic download link for unknown supported URL, codec fallback and unavailable state. Keep file name separate from caption; update DTO/event/frontend together if adding attachment name.
- [ ] GREEN: extend current parser/ingestor/UI owners. Do not synthesize fake text for media-only messages. Do not download external media in backend or add MinIO in this task.
- [ ] Verify: `dotnet test tests/Clawbot.Infrastructure.Tests --filter FullyQualifiedName~PancakeWebhookMediaTests`; frontend `npx playwright test e2e/inbox-webhook-media.spec.ts --config=playwright.config.mjs` and `npm run build`. Assert one DB row per message, URL and caption preserved; commit scoped changes.

### Task 8: SignalR reconnect catches up from SQL

**Files:** `src/frontend/clawbot-web/src/features/conversations/useInboxRealtime.ts`; tests `src/frontend/clawbot-web/e2e/inbox-webhook-reconnect.spec.ts`.
**Interfaces:** existing conversation list/count/detail query keys; reconnect callback; server SQL queries. Depends on Task 7 media event compatibility; no Pancake history API.

- [ ] RED: disconnect SignalR, commit text and media through webhook, reconnect. Assert list/count/active detail refresh, missing messages appear once with URL/caption, and no page reload is required.
- [ ] GREEN: invalidate/refetch existing query keys on reconnect, preserving ID dedup; cleanup on unmount/logout prevents stale updates. Keep existing automatic reconnect behavior.
- [ ] Verify: frontend `npx playwright test e2e/inbox-webhook-reconnect.spec.ts --config=playwright.config.mjs`; `npm run build`; commit scoped changes.

### Task 9: AI scheduling recovery, owner echo and Sale handover

**Files:** `src/shared/Clawbot.Infrastructure/Messaging/ChannelInboundMessageConsumer.cs`, existing AiAutoReplyResumer/debouncer/resume jobs only where proof fails; tests `tests/Clawbot.Infrastructure.Tests/PancakeWebhookRecoveryTests.cs`. Include existing outbound/ingestor owners only for an echo race reproduced by tests.
**Interfaces:** existing ingestor result, AI scheduler/resumer and Sale send contracts; no new sending API/outbox.

- [ ] RED: after message commit, fail scheduling then replay/recover. Trace existing sweeper first and assert one eventual reply without duplicate message. Media-only has no synthetic customer prose; owner echo and comments keep existing eligibility policy.
- [ ] RED: owner echo arrives before and after Sale send response; assert one logical message, no AI response to owner, and handover pause respected. Tests use provider fake, never live customers.
- [ ] GREEN: reuse sufficient recovery paths; otherwise extend responsible consumer/resumer and dedup owner. Do not rely on redelivery alone after business dedup skips scheduling. No new queue/service unless required by demonstrated invariant.
- [ ] Verify: `dotnet test tests/Clawbot.Infrastructure.Tests --filter FullyQualifiedName~PancakeWebhookRecoveryTests`; run affected outbound/ingestor tests after any change. Record reply/provider call counts and commit scoped changes.

### Task 10: Broker topology and cutover gate

**Files:** `src/shared/Clawbot.Infrastructure/DependencyInjection.cs`, existing production compose/runbook and smoke scripts; tests `tests/Clawbot.Infrastructure.Tests/PancakeWebhookDeliveryTests.cs`; security checks owned by Tasks 3/5/6; status checks owned by Tasks 1/11.
**Interfaces:** direct IBus.Publish; existing MassTransit inbound queue and RabbitMQ persistent volume; no new broker/service or outbox.

- [ ] RED: real isolated broker fixture declares consumer topology before webhook activation. Stop worker, publish, restart worker and assert exactly one stored message; restart broker retaining volume and repeat. Assert confirmations enabled, durable queue/binding and persistent message. Report actual endpoint name from runtime configuration.
- [ ] RED: broker unavailable/confirmation timeout returns 200 with tenant/message-ID log and no SQL outbox row. Partial fan-out retains successful tenants; lost confirmation/replay dedups without repeated AI response. Five seconds is initial publish budget only; verify vendor callback timeout via smoke before release.
- [ ] GREEN: use existing queue declarations, add startup/deploy readiness check for binding before enabling webhook. Verify only one inbound consumer instance active if relying on ConcurrentMessageLimit=1; preserve outbox settings for unrelated flows.
- [ ] Document error-queue alert, replay by tenant/message ID, retention and no-purge rule in existing production runbook. Shared-page fan-out retains current AI policy; list risk of multiple replies and require operator decision before enabling AI in multiple tenants on the same page. Use isolated pages or disabled AI for smoke; do not invent automatic tenant selection.
- [ ] Verify: `dotnet test tests/Clawbot.Infrastructure.Tests --filter FullyQualifiedName~PancakeWebhookDeliveryTests`; run affected guard/endpoint tests, `git diff --check`. Record row/provider-call counts, broker/worker restart proof and redacted logs. Task 11 removes poller only after this gate passes; Task 12 full verification remains final. No deployment or live customer sends are authorized by this document.

- [ ] Before Task 11, prove SPEC 8.1 media fixtures traverse webhook -> real broker -> SQL -> UI with poller disabled in test. Include Task 8 reconnect and Task 9 AI proof; distinguish unsupported provider capability from missing webhook coverage. Missing webhook coverage for currently supported media blocks cutover.

### Task 11: Bỏ polling + cập nhật ChannelHealthService

**Precondition bắt buộc:** Tasks 2/7/8/9/10 hoàn tất ma trận SPEC §8.1. Trước khi xóa file, tắt poller trong test và chứng minh ảnh/video/audio/file đi hết webhook → RabbitMQ → SQL → UI. Không dùng kết quả polling để chứng minh webhook. Capability vendor thiếu webhook là blocker; không âm thầm bỏ khả năng nhận media đang có.

**Files:**
- Delete: `src/api/Clawbot.Api/Services/PancakePollingService.cs`
- Delete: `tests/Clawbot.Api.Tests/Services/PancakePollingServiceTests.cs`, `tests/Clawbot.Api.Tests/Services/PancakePollingRegistrationTests.cs`
- Modify: `src/api/Clawbot.Api/Program.cs:244-248`
- Modify: comment tại `src/api/Clawbot.Api/Endpoints/DemoEndpoints.cs:100`, `tests/Clawbot.Api.Tests/Integration/DemoEndpointTests.cs:14`
- Modify: `src/api/Clawbot.Api/Services/ChannelHealthService.cs`
- Modify: `tests/Clawbot.Api.Tests/Services/ChannelHealthServiceTests.cs`

**Interfaces:**
- Consumes: `PancakeWebhookOptions` (Task 3), `Inbox.ConnectionStatus` (Task 1).
- Produces: `ChannelHealthService(AppDbContext db, IOptions<PancakeWebhookOptions> webhookOptions)`; checks: `config`, `outbound`, `webhook` (token ≥ 32), `connection` (không inbox nào `disconnected`).

- [ ] **Step 1: Xóa polling** — xóa 3 file trên; trong `Program.cs` xóa khối:

```csharp
// Passive candidate: no provider polling until the release is proven and activated.
if (!Clawbot.Infrastructure.Hosting.ServiceStartupMode.IsPassive(builder.Configuration))
{
    builder.Services.AddHostedService<PancakePollingService>();
}
```

Sửa comment `DemoEndpoints.cs:100` và `DemoEndpointTests.cs:14`: thay `PancakePollingService` bằng `webhook /webhooks/pancake/{token}`. `grep -rn "PancakePollingService" src tests` → không còn. `DemoTraceService`, `DemoRuntimeConfigStore`, HttpClient `"Pancake"` vẫn được nơi khác dùng — giữ (`grep` để xác nhận; nếu không còn ai dùng thì xóa đăng ký tương ứng).

- [ ] **Step 2: Write the failing health tests** — trong `ChannelHealthServiceTests.cs`, mọi `new ChannelHealthService(fixture.Db)` → `new ChannelHealthService(fixture.Db, WebhookOptions())`; thêm helper và test:

```csharp
    private static Microsoft.Extensions.Options.IOptions<Clawbot.Infrastructure.Channels.Pancake.PancakeWebhookOptions> WebhookOptions(
        string token = "0123456789abcdef0123456789abcdef") =>
        Microsoft.Extensions.Options.Options.Create(new Clawbot.Infrastructure.Channels.Pancake.PancakeWebhookOptions { Token = token });

    [Fact]
    public async Task GetPancakeAsync_ShortWebhookToken_WebhookDegraded()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);

        var report = await new ChannelHealthService(fixture.Db, WebhookOptions(token: "short")).GetPancakeAsync();

        report.Checks.Single(c => c.Name == "webhook").Status.Should().Be("degraded");
    }

    [Fact]
    public async Task GetPancakeAsync_DisconnectedInbox_ConnectionDegraded()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");
        inbox.ApplyConnectionStatus("disconnected", DateTimeOffset.UtcNow);
        fixture.Db.Inboxes.Add(inbox);
        await fixture.Db.SaveChangesAsync();

        var report = await new ChannelHealthService(fixture.Db, WebhookOptions()).GetPancakeAsync();

        report.Checks.Single(c => c.Name == "connection").Status.Should().Be("degraded");
        report.Status.Should().Be("degraded");
    }
```

Cập nhật test cũ: `report.Checks.Should().HaveCount(3)` → `HaveCount(4)`; test `NoConfigs` (`OnlyContain(c => c.Status == "degraded")`) → chỉ assert `config` và `outbound` degraded (khi không có inbox, `connection` là ok, `webhook` ok với token hợp lệ). Test nào đang kiểm "webhook secret/signature" → đổi sang kiểm token. Nếu `ChannelFixture` tạo tenant/inbox theo cách khác, dùng cách của fixture.

- [ ] **Step 3: Run to verify fail** — `dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~ChannelHealthServiceTests"` → build FAIL (constructor 2 tham số chưa có).

- [ ] **Step 4: Implement** — trong `ChannelHealthService.cs`:

```csharp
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
        var tokenOk = _webhook.Token.Length >= PancakeWebhookOptions.MinTokenLength;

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
```

Xóa `HasSupportedWebhookSignature`. Thêm `using Clawbot.Infrastructure.Channels.Pancake;` và `using Microsoft.Extensions.Options;`. Tìm nơi khởi tạo `ChannelHealthService` thủ công: `grep -rn "new ChannelHealthService" src tests` → sửa theo constructor mới (DI tự giải quyết nếu đăng ký scoped).

- [ ] **Step 5: Run tests** — `dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~ChannelHealthServiceTests"` → PASS.

- [ ] **Step 6: Commit**

```bash
git add -A src/api tests/Clawbot.Api.Tests
git commit -m "feat(pancake): remove polling; health reports webhook token and page connection

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 12: Verification toàn bộ + smoke thật

**Files:**
- Modify: `.sdd/specs/17-webhook-realtime-inbox/PLAN.md` (một dòng ghi chú "thay thế một phần", trỏ tới spec này)

- [ ] **Step 1: Build + full test**

Run: `dotnet build Clawbot.sln -warnaserror` → 0 error, 0 warning.
Run: `dotnet test Clawbot.sln` → toàn bộ PASS. Ghi số test pass/fail vào mô tả PR. Nếu có test fail không liên quan, ghi rõ tên và lý do, không bỏ qua im lặng.

- [ ] **Step 2: Quét dư thừa**

Run: `grep -rn "PancakePollingService\|PancakeHmacMiddleware\|webhooks/pancake/{tenantSlug}\|PANCAKE_WEBHOOK_SECRET" src tests deploy .env.example` → không còn kết quả.

- [ ] **Step 3: Ghi chú SPEC-17** — thêm dưới dòng `**Gate vendor mới đối chiếu:**` trong `.sdd/specs/17-webhook-realtime-inbox/PLAN.md`:

```markdown
**Thay thế một phần 2026-12-04:** route `{tenantSlug}` + HMAC và `PancakePollingService` đã được thay bằng một URL `/webhooks/pancake/{token}` (token + IP `203.171.22.6`), định tuyến theo `page_id` qua mọi tenant — xem `docs/superpowers/specs/2026-12-04-pancake-unified-webhook-design.md`. History sync / reconciliation vẫn theo phase này.
```

- [ ] **Step 4: Smoke local qua nginx + gateway** — chạy stack docker local (`deploy/docker-compose.yml`) với `PANCAKE_WEBHOOK_TOKEN` = chuỗi 64 hex và `Pancake__Webhook__AllowedIps=` (rỗng, vì máy local không phải IP Pancake). Seed 1 Inbox `pzl_smoke`. Chạy:

```powershell
$env:CLAWBOT_PUBLIC_BASE_URL = "http://localhost"
$env:PANCAKE_WEBHOOK_TOKEN = "<token>"
$env:PANCAKE_WEBHOOK_PAYLOAD = '{"page_id":"pzl_smoke","event_type":"messaging","data":{"conversation":{"id":"pzl_smoke_c","type":"INBOX","from":{"id":"u","name":"K"}},"message":{"id":"m_smoke_1","message":"hi","type":"INBOX","from":{"id":"u","name":"K"},"attachments":[]},"post":null}}'
./deploy/pancake-webhook-replay.ps1
```

Expected: `-> 200`; tin `m_smoke_1` xuất hiện trong Inbox UI qua SignalR. Đổi token sai → `404`. Bật lại `AllowedIps=203.171.22.6` → request từ máy local `404` (xác nhận lớp IP đọc đúng vị trí `X-Forwarded-For` qua nginx + gateway).

- [ ] **Step 5: Smoke thật với Pancake (cần người dùng)**
  1. Deploy lên môi trường có HTTPS, đặt `Pancake__Webhook__Token`.
  2. Pancake → Subscription → Connections: bật webhook cho page cần nhận.
  3. Settings → Tools → Webhook: dán `https://<domain>/webhooks/pancake/<token>` → **Verify and Save** phải thành công.
  4. Chạy ma trận SPEC §8.1: text/comment, ảnh không text, caption+ảnh, video, audio, file và sticker trên page Zalo/TikTok `ttm_` theo capability. Ghi fixture callback thực tế đã khử dữ liệu nhạy cảm; assert DB, realtime và reload/reconnect không trùng tin. Thực hiện khi poller tắt trong test; không đủ webhook coverage thì chưa cutover.
  5. Nhắn vào một page **khác** đã tick nhưng chưa dán URL riêng → xác nhận URL dùng chung cho cả gói hay theo từng page.
  6. Kiểm log: không có dòng chứa token; page chưa kết nối hiện warning EventId 9132.

- [ ] **Step 6: Commit**

```bash
git add .sdd/specs/17-webhook-realtime-inbox/PLAN.md
git commit -m "docs(spec-17): note partial supersession by unified Pancake webhook

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```
