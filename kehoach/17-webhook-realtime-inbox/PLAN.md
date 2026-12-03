# Phase Webhook — SDD & Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: dùng `superpowers:executing-plans` để thực hiện tuần tự theo task/batch. Đọc phần SDD trong chính file này trước khi triển khai; cập nhật checkbox và bằng chứng sau mỗi task. Chỉ dùng sub-agent khi được người dùng cho phép.

**Goal:** Sale dùng giao diện ClawBot để chat hai chiều với khách hàng; nhận tin mới qua webhook, gửi qua API Pancake, cập nhật UI bằng SignalR và có đồng bộ lịch sử/đối soát để bù dữ liệu.

**Architecture:** Webhook được xác thực tại Gateway, lưu nhận cùng transactional outbox rồi xử lý qua MassTransit/RabbitMQ. Tin Sale gửi được lưu trước khi gọi Pancake; kết quả gửi, tin phản chiếu và UI dùng chung định danh. History sync và reconciliation đọc API theo phân trang, dùng chung pipeline chuẩn hóa và chống trùng.

**Tech Stack:** .NET 8/C# 12, ASP.NET Core, YARP, EF Core 8, SQL Server 2022, MassTransit/RabbitMQ, Redis, Hangfire, MinIO, React 19/TypeScript, TanStack Query, SignalR, xUnit, Playwright.

**Spec:** Phần 1–7 của file này là SDD; phần 8–12 là kế hoạch thực hiện và nghiệm thu của cùng **SPEC-17 / Phase Webhook**. Liên quan SPEC-01, SPEC-12 và SPEC-15; quyết định của phase này áp dụng cho luồng chat production.

**Ngày lập:** 2026-10-17.

**Trạng thái:** `PLANNED` — mới lập tài liệu; chưa triển khai code, chạy migration, push hoặc deploy theo phase này.

**Bổ sung 2026-11-05:** [SPEC-19](../19-independent-lead-scoring/SPEC.md) / [PLAN-19](../19-independent-lead-scoring/PLAN.md) tái sử dụng `InboxMessageCommitted` cho subscriber chấm Lead độc lập. Hai phase dùng một contract, queue notifier/Lead riêng. SPEC-19 không yêu cầu triển khai toàn bộ webhook phase; giữ scoring và Sale scope hiện hữu, chỉ tin mới từ activation.

**Setup lịch sử 2026-11-05:** `C:/Users/Admin/Documents/hoc/clawbot-worktrees/pancake-webhook-inbox`, branch `feat/pancake-webhook-inbox`;10 Channel unit tests baseline pass tại worktree đó, chưa có implementation/integration proof. [TASKS](TASKS.md) có23 task con WH-00..22; routing hiện tại được thay thế ở dòng dưới.

**Workspace/ưu tiên thay thế:** người dùng ưu tiên Self-learning → Lead → Webhook; từ đây triển khai tại worktree tích hợp `C:/Users/Admin/Documents/hoc/clawbot-worktrees/self-learning-lead-webhook`, branch `feat/self-learning-lead-webhook`. Root/hai worktree cũ là snapshot; WH-00 và BASELINE.json giữ nguồn test/setup lịch sử, không phải kết quả test ở worktree mới. WH-02 kiểm delta candidate Lead/Self-learning hiện có, không import code cùng branch lần nữa. WORKSPACE.json và master plan là nguồn routing hiện tại.

**Gate vendor mới đối chiếu:** [RESEARCH](RESEARCH.md) xác nhận tài liệu webhook messaging chưa mô tả signature/HMAC và chưa chứng minh coverage page `pzl_`. Các yêu cầu HMAC bên dưới là thiết kế bảo mật nội bộ, **chưa phải bằng chứng tương thích vendor**. WH-01 phải xác minh callback/auth/challenge thật trước code/cutover; nếu vendor không hỗ trợ cơ chế đang giả định, cần review thiết kế/RFC theo Constitution, không bỏ auth để chạy. Không dùng tài liệu Pancake POS thay cho messaging.

**Quyết định realtime đã chốt 2026-11-05:** một API instance active, khoảng 10 Sale; tái sử dụng SignalR + Redis Pub/Sub bridge hiện có, **không dùng Redis Backplane hoặc Redis Streams** trong phase này. [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md) thay yêu cầu backplane vô điều kiện trước staging của ADR-004. [TRAFFIC](TRAFFIC.md) ghi topology, số đo và profile tải chưa chạy; quyết định thiết kế đã duyệt không phải bằng chứng runtime/capacity.

## Global Constraints

- Backend .NET 8/C# 12; database Microsoft SQL Server 2022; giữ dependency flow của dự án.
- DDL trong `deploy/migrations/` là nguồn schema; EF chỉ ánh xạ. Không dùng `EnsureCreated`, không sinh schema bằng EF migration.
- Tận dụng MassTransit, SQL outbox, Redis, Hangfire, SignalR và MinIO đang có; thêm dependency phải theo RFC của dự án.
- Một API active phục vụ Inbox Hub trong staging/production; API dùng notifier trực tiếp, AgentService dùng Redis bridge về API. Không cấu hình `AddStackExchangeRedis`, Redis Streams hoặc dịch vụ WebSocket mới; nhiều API active phải có quyết định kiến trúc riêng trước scale theo RFC-003.
- HMAC-SHA256 được kiểm tra trên raw body tại Gateway trước khi deserialize; so sánh constant-time. API vẫn xác thực lại theo tenant.
- Không ghi credentials, query chứa token, raw message hoặc URL media có chữ ký vào log/tài liệu kiểm thử.
- Nội dung raw tuân thủ retention 30 ngày; webhook receipt và media phải tham gia chính sách retention/quyền truy cập.
- Giữ tenant/inbox authorization cho HTTP, SignalR, job nền và file; không suy diễn quyền từ Page ID người dùng gửi lên.
- `Demo:Mode=false` vẫn nhận webhook và chạy job production. `Clawbot:StartupMode=passive` không consume queue, chạy job hoặc gọi API gửi tin.
- Phạm vi hiện tại là chuẩn bị tài liệu/worktree/task ledger theo yêu cầu mới; những checkbox triển khai bên dưới dành cho lần thực hiện sau.

---

## 1. Phạm vi đã chốt

### 1.1. Kết quả người dùng nhận được

1. **Chat văn bản hai chiều:** webhook nhận tin, gửi tin an toàn, UI cập nhật qua SignalR, chống trùng và khôi phục sau mất mạng.
2. **Lịch sử và đối soát:** nhập lịch sử theo phân trang, UI tải thêm khi cuộn lên, job định kỳ bù tin thiếu.
3. **Ảnh/file:** nhận tin không có văn bản, hiển thị và gửi ảnh/file theo khả năng API từng kênh; các tính năng khác chỉ hiện khi kênh hỗ trợ.

Sale thực hiện các thao tác chat trong ClawBot. Pancake tiếp tục làm kết nối phía sau tới Zalo/Messenger và các kênh được hỗ trợ. Phase này không bao gồm chuyển sang tích hợp trực tiếp từng nền tảng hay thay toàn bộ sản phẩm Pancake như quản lý đơn hàng, quảng cáo, broadcast.

### 1.2. Quyết định tên file và trách nhiệm

| Tên sau phase | Trách nhiệm |
|---|---|
| `PancakeWebhookService` | Tiếp nhận webhook hợp lệ, ghi receipt và outbox; không có vòng lặp đọc tin |
| `PancakeWebhookConsumer` | Đọc receipt từ queue, resolve inbox/page và chuẩn hóa sự kiện |
| `PancakeMessageNormalizer` | Chuẩn hóa tin từ webhook/API về cùng dữ liệu nội bộ |
| `PancakeHistorySyncJob` | Nhập lịch sử có phân trang, checkpoint và khả năng tiếp tục |
| `PancakeReconciliationJob` | Đối soát định kỳ, bù tin thiếu và kết quả gửi chưa rõ |
| `PancakeConversationClient` | Đọc hội thoại/tin theo API và chuẩn hóa cursor của nhà cung cấp |

**Xóa** `src/api/Clawbot.Api/Services/PancakePollingService.cs` và đăng ký hosted service tương ứng khi các đường thay thế hoàn tất. Chuyển những phần mapping/API còn dùng sang các file đúng trách nhiệm trước khi xóa.

Các test runtime mang tên `PancakePollingServiceTests` và `PancakePollingRegistrationTests` được chuyển coverage sang normalizer, webhook registration và sync jobs rồi xóa file cũ. Tài liệu lịch sử/commit cũ giữ nguyên để còn truy vết. Code runtime cuối phase không còn type/registration `PancakePollingService` hoặc vòng đọc tin mỗi 10 giây.

### 1.3. Lịch đối soát

- Webhook là đường nhận tin mới chính.
- `PancakeReconciliationJob`: mặc định mỗi **5 phút**, cửa sổ chồng lấp **15 phút**, cấu hình được; duyệt đủ trang trong cửa sổ chứ không chỉ lấy trang đầu.
- History sync là job có chủ đích theo inbox, có tiến độ và tiếp tục sau restart; không tự quét toàn bộ lịch sử mỗi lần startup.
- Đọc tối đa dữ liệu API cho phép; chỉ báo hoàn tất khi đã đi hết cursor trong phạm vi yêu cầu. Có giới hạn/rate limit phải hiển thị trạng thái thật, không báo đủ lịch sử.

## 2. Hiện trạng mã nguồn khi lập kế hoạch

Snapshot local: HEAD `d2d639e6b81c88b3cccd8d7bfbed54e2d5433cb2`, có thay đổi chưa commit từ công việc trước. Đây là mốc khảo sát, không phải khẳng định production đang chạy cùng HEAD. Khi bắt đầu implement, đối chiếu lại branch và manifest release thực tế.

| File hiện có | Nhận xét cần xử lý |
|---|---|
| `src/api/Clawbot.Api/Endpoints/WebhookEndpoints.cs` | Nhận `/webhooks/pancake/{tenantSlug}`, verify và ingest trực tiếp trong HTTP request |
| `src/gateway/Clawbot.Gateway/appsettings.json` | Route mặc định là `/webhook/{**catch-all}`, lệch đường API |
| `src/gateway/Clawbot.Gateway/Middleware/PancakeHmacMiddleware.cs` | Dùng secret chung; phải giữ HMAC tại Gateway và đồng nhất cấu hình tenant/header/encoding với API |
| `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeChannelAdapter.cs` | Đã có gửi văn bản; parser bỏ tin không có text, suy đoán platform theo tiền tố page |
| `src/api/Clawbot.Api/Endpoints/InboxEndpoints.cs` | Sale gửi: gọi Pancake trước khi lưu DB; chi tiết hội thoại tải toàn bộ messages |
| `src/shared/Clawbot.Infrastructure/Channels/ChannelMessageIngestor.cs` | Có dedup; truy vấn external ID hiện theo tenant, cần khớp phạm vi unique index mới |
| `deploy/migrations/0023_messages_external_id_index.sql` | Đã có unique `(tenant_id, external_message_id)`; phải migrate index có chủ đích, không tạo index trùng hoặc bỏ qua dữ liệu cũ |
| `src/shared/Clawbot.Infrastructure/Messaging/ChannelInboundMessageConsumer.cs` | Ingest rồi lên lịch AI; cần phân biệt tin live, lịch sử, đối soát và owner echo |
| `src/shared/Clawbot.Infrastructure/DependencyInjection.cs` | Đã có bus outbox; `QueryDelay` hiện 10 giây, ảnh hưởng mục tiêu realtime |
| `src/api/Clawbot.Api/Hubs/InboxHub.cs`, `SignalRInboxNotifier.cs`, `RedisInboxEventRelay.cs` | Đã có hub, phân nhóm và relay giữa host |
| `src/frontend/clawbot-web/src/features/conversations/useInboxRealtime.ts` | Đã nghe message/status/conversation; reconnect chỉ cập nhật trạng thái, chưa tải bù dữ liệu |
| `src/frontend/clawbot-web/src/features/conversations/ConversationsPage.tsx` | Có gửi text/trạng thái tin; UI retry hiện tập trung vào tin AI |

Những thay đổi LLM/orchestrator có sẵn trong working tree không thuộc phase. Không stash/reset/stage chúng cùng SPEC-17.

## 3. Luồng dữ liệu đích

```mermaid
flowchart TD
    P[Pancake] -->|Webhook| G[Gateway: HMAC, route, rate limit]
    G --> W[PancakeWebhookService]
    W -->|Một transaction| R[SQL receipt + outbox]
    R --> Q[MassTransit / RabbitMQ]
    Q --> WC[PancakeWebhookConsumer + Normalizer]
    WC --> IC[ChannelInboundMessageConsumer]
    H[HistorySyncJob / ReconciliationJob] --> IC
    IC --> DB[SQL messages + sự kiện sau commit]
    DB --> CQ[RabbitMQ: committed-event fan-out]
    CQ --> L[Queue Lead độc lập]
    CQ --> C[Queue Chat: guard + debounce]
    CQ --> N[Queue notification: IInboxNotifier theo host]
    N -->|Tại API| HUB[SignalR tại một API active]
    N -->|Tại AgentService| RED[Redis Pub/Sub bridge]
    RED --> RELAY[RedisInboxEventRelay tại API]
    RELAY --> HUB
    HUB --> UI[UI Sale theo quyền]
    UI -->|POST gửi + clientMessageId| S[API: lưu pending_send + outbox]
    S --> O[Outbound consumer]
    O -->|API gửi| P
    O --> DB
```

### 3.1. Nhận webhook bền vững

1. Gateway kiểm tra HMAC trên raw bytes và forward đúng đường; API xác thực tenant và page thuộc inbox active.
2. `PancakeWebhookService` ghi receipt và publish `PancakeWebhookReceived` qua **scoped** `IPublishEndpoint`; `SaveChangesAsync` commit receipt + bus outbox cùng transaction.
3. Trả `200` sau commit để xác nhận nhận; DB lỗi trả `503` và không báo đã nhận. Không phải chờ RabbitMQ/LLM/embedding chạy xong.
4. Receipt giữ payload mã hóa, hash và metadata cần replay; không lưu token/header xác thực. Receipt trùng trả `200`, không tạo thêm công việc.
5. Consumer chuẩn hóa và publish tin qua outbox; retry transient, sự kiện lỗi được giữ để xử lý lại. Payload hợp lệ nhưng event chưa hỗ trợ được ghi `unsupported`, có metric; JSON hỏng trả `400`.

Gateway dùng cấu hình HMAC được ánh xạ theo `tenantSlug`, lấy từ cấu hình bảo vệ qua env/config đang có; không thêm project reference tới API/DB. Giữ header/encoding thống nhất với cấu hình API, dùng test cấu hình để chặn drift. Không tắt HMAC để khắc phục route.

### 3.2. Gửi tin an toàn

1. UI tạo `clientMessageId` một lần cho một lần soạn/gửi, giữ nguyên khi retry cùng yêu cầu.
2. Backend kiểm tra quyền inbox, nội dung, lưu message `pending_send`, request key và command outbox cùng transaction; trả `202` cùng message đã lưu.
3. Outbound consumer claim message bền vững trước POST. Trùng command không được gọi provider lần nữa; tôn trọng thứ tự gửi trong cùng hội thoại.
4. Có xác nhận thành công: lưu `ExternalMessageId`, chuyển `sent`, phát message/status sau commit.
5. Bị từ chối chắc chắn: `send_failed`. Timeout/mất response hoặc crash sau khi bắt đầu gửi: `outcome_unknown`; reconciliation xử lý trước quyết định gửi lại.
6. Echo có thể tới trước response gửi. Ghép theo external ID hoặc correlation ID khi provider hỗ trợ; chỉ dùng heuristic làm tín hiệu đối soát, không tự loại một tin khách/tin Sale chỉ vì trùng text.

Không tuyên bố exactly-once phía Pancake nếu API không hỗ trợ idempotency. Kết quả chưa rõ phải hiện đúng trạng thái và không tự retry POST.

### 3.3. SignalR và khôi phục

**Topology đã chốt:** một API active giữ các kết nối `/hubs/inbox`; Gateway và AgentService không phải API replica. Dùng Hub/client và Redis hiện có. Consumer notification gọi `IInboxNotifier`: API gửi trực tiếp qua `SignalRInboxNotifier`; AgentService publish qua `RedisBridgeInboxNotifier` để `RedisInboxEventRelay` tại API đẩy lên Hub. Mỗi delivery chọn đường theo host, không vừa publish bridge vừa gửi trực tiếp; relay không publish ngược lại bus/bridge. Redelivery có thể lặp event nên UI hợp nhất theo ID. Không dùng Redis Backplane/Redis Streams theo [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md).

DB là dữ liệu chuẩn. SignalR thông báo thay đổi sau commit, không phải kho lưu tin. Khi reconnect hoặc mở lại trang, UI lấy lại danh sách, counts và trang tin mới nhất; các trang lịch sử được invalidate/tải lại theo cursor để không giữ khoảng trống.

HTTP gửi tin vẫn hoạt động khi SignalR mất kết nối. UI hiển thị trạng thái kết nối và dữ liệu chưa đồng bộ. Quyền inbox được kiểm tra cả khi gọi HTTP, join group và truy cập file; thay đổi quyền phải làm connection cũ ngừng nhận dữ liệu không còn được phép.

Redis Pub/Sub có thể mất notification khi gián đoạn; queue ACK không chứng minh trình duyệt đã nhận. Lỗi push không được rollback message, làm mất intent hoặc ngăn Lead/Chat xử lý. Khôi phục UI bằng query/cursor, không dùng bridge làm durable backlog. WH-07/WH-11 phải chứng minh hành vi này và tránh tạo relay không giới hạn dưới burst; WH-20 đo một API với 20 tab synthetic. Trước tăng số API active phải review fan-out/routing, không chỉ nhân container.

## 4. Hợp đồng dữ liệu và trạng thái

### 4.1. Hợp đồng cần bổ sung, tên dùng thống nhất giữa các task

Các khai báo dưới đây là thiết kế để implement, chưa phải code hiện có:

```csharp
// SharedKernel/Channels — thêm tham số optional để đọc được message cũ đang nằm trong queue.
public sealed record ChannelInboundMessageReceived(
    Guid TenantId, ChannelMessage Message,
    string Source = "legacy", DateTimeOffset? AcceptedAt = null);
public sealed record PancakeWebhookReceived(Guid TenantId, Guid ReceiptId);
public sealed record ChannelOutboundMessageRequested(Guid TenantId, Guid MessageId);
public sealed record InboxMessageCommitted(Guid TenantId, Guid MessageId);
public sealed record ChannelAutomationRequested(Guid TenantId, Guid MessageId);

// Api.Contracts/Inbox — mở rộng SendMessageRequest hiện tại.
public sealed record SendMessageRequest(
    string Content,
    string ContentType = "text",
    Guid? ClientMessageId = null,
    IReadOnlyList<Guid>? AttachmentIds = null);

public sealed record MessageCursorPage(
    IReadOnlyList<MessageDto> Items, string? NextCursor, bool HasMore);

// Chuẩn hóa vào ChannelMessage: thêm danh sách này làm field optional cuối record.
public sealed record ChannelAttachment(
    string ExternalId, string Kind, string? FileName,
    string? MimeType, long? SizeBytes, string? SourceUrl);

// Infrastructure/Channels/Pancake — hợp đồng page đã được client chuẩn hóa.
public sealed record PancakePage<T>(
    IReadOnlyList<T> Items, string? NextCursor, bool HasMore);
public sealed record PancakeConversationRef(
    string ExternalThreadId, DateTimeOffset? UpdatedAt);

// Api/Services — kết quả nhận, endpoint ánh xạ sang HTTP.
public sealed record PancakeWebhookAcceptResult(
    int StatusCode, Guid? ReceiptId, string? ErrorCode);
```

- `Source`: `webhook`, `history`, `reconciliation`, `live-poll`, `legacy`. `live-poll` chỉ phục vụ producer polling trong giai đoạn chuyển tiếp. Tin queue cũ thiếu field dùng `legacy`, giữ tương thích Inbox/Chat; không tự coi là tin live đủ điều kiện Lead mới. `AcceptedAt` do ingress nội bộ gán một lần, không cập nhật khi retry; thiếu timestamp không tham gia Lead scoring mới.
- `InboxMessageCommitted` chứa ID, consumer tải message đã commit để gọi notifier hiện có; status lấy từ DB, không hardcode `sent`.
- Subscriber Lead của SPEC-19 đăng ký AgentService/queue riêng, không phụ thuộc Chat automation eligibility/toggle; kiểm tra durable intent và activation của riêng Lead. History/reconciliation không tạo intent Lead hoặc kéo dữ liệu cũ vào scoring. Notifier subscriber không ACK thay Lead subscriber.
- `ChannelAutomationRequested` là durable intent chỉ tạo cho tin eligible. Consumer tải lại trạng thái/eligibility, gọi đường debounce hoặc comment job hiện có; redelivery phải dùng cùng message ID và guard hiện hành để không gửi thêm phản hồi. History/reconciliation không tạo intent này.
- `PancakeWebhookService.AcceptAsync(string tenantSlug, byte[] rawBody, IReadOnlyDictionary<string,string> headers, CancellationToken ct)` trả `Task<PancakeWebhookAcceptResult>`; endpoint chịu trách nhiệm ánh xạ HTTP.
- `PancakeConversationClient.GetConversationsAsync(Guid tenantId, Guid inboxId, string? cursor, CancellationToken ct)` trả `Task<PancakePage<PancakeConversationRef>>`; `GetMessagesAsync(Guid tenantId, Guid inboxId, string externalThreadId, string? cursor, CancellationToken ct)` trả `Task<PancakePage<ChannelMessage>>`. Cursor nội bộ là opaque; client ánh xạ response API, không tự giả định tăng số trang. `ExternalThreadId` luôn là composite `page_id:thread_id`; chỉ tách thành provider thread ID tại adapter/client.
- `PancakeMessageNormalizer.NormalizeWebhook(JsonElement payload, string platform, string pageId)` trả `IReadOnlyList<ChannelMessage>`; `NormalizeMessage(JsonElement message, JsonElement conversation, string platform, string pageId)` trả `ChannelMessage`. Platform/page lấy từ inbox đã resolve. Cả webhook và client đọc API dùng cùng quy tắc thread ID, sender, timestamps và attachment.
- Bổ sung overload `IChannelMessageIngestor.IngestAsync(Guid tenantId, ChannelMessage message, string source, DateTimeOffset? acceptedAt, CancellationToken ct = default)` trả `Task<IngestResult>` trong file interface hiện có `Channels/ChannelMessageIngestor.cs`. Overload cũ giữ compatibility và chuyển tiếp với `source="legacy"`, `acceptedAt=null`; consumer truyền nguyên `msg.Source`/`msg.AcceptedAt` vào overload mới. Eligibility/unread/side effects được quyết định bên trong transaction ingest, không bị mất khi event đi qua queue. Đây là hợp đồng chung với SPEC-19; không tạo overload/record cạnh tranh ở hai phase.

### 4.2. Trạng thái gửi

```text
pending_send -> sending -> sent
                       -> send_failed
                       -> outcome_unknown
send_failed -> pending_send        (retry có kiểm soát)
outcome_unknown -> sent             (đối soát tìm thấy xác nhận)
outcome_unknown -> send_failed      (chỉ khi có bằng chứng provider chưa nhận)
```

`sent` nghĩa provider xác nhận nhận yêu cầu gửi, không tự suy ra khách đã nhận/đọc. `delivered`, `read`, typing từ khách chỉ thêm khi kênh có sự kiện tương ứng; UI không tạo trạng thái giả.

### 4.3. Nhất quán và chống trùng

- Conversation: `(tenant_id, platform, page_id:thread_id)` theo convention composite thread hiện có.
- Message có external ID: unique filtered `(tenant_id, conversation_id, external_message_id)`; đổi index cũ và truy vấn dedup cùng một batch schema/code.
- Outbound request: unique filtered `(tenant_id, sender_user_id, client_message_id)`. Cùng key và cùng payload trả message cũ; cùng key nhưng khác conversation/nội dung/attachment trả `409`.
- Receipt: unique `(tenant_id, page_id, receipt_key)`; receipt key là event ID nếu có, fallback hash raw body. Dedup receipt chỉ chống transport replay; business dedup vẫn dùng message ID.
- Consumer xử lý cạnh tranh dựa vào unique constraint/transaction, không chỉ `AnyAsync` rồi insert. Vi phạm unique đúng khóa được trả thành dedup; không nuốt lỗi DB khác.
- Cùng text nhưng khác external ID là hai tin riêng biệt. Owner echo không được đổi tên/avatar khách và không kích hoạt AI.
- `LastMessageAt` lấy max timestamp hợp lệ; backfill không kéo hội thoại mới xuống do ghi lại timestamp cũ.

### 4.4. Lịch sử và automation

Lưu `ingress_source` và `automation_eligible` trên message. Tin `history`/`reconciliation` mặc định `automation_eligible=false`: không gọi AI, auto-comment, gửi DM, tạo unread mới hoặc thông báo tin live. Những job/resumer quét tin treo cũng phải lọc eligibility, không chỉ consumer.

Tin webhook live giữ policy AI hiện tại và cơ chế Sale tiếp quản; owner echo không tự bật AI. Tin lịch sử có thể bổ sung contact/conversation/media nhưng không ghi đè định danh người chat bằng thông tin admin/page.

## 5. Thiết kế lưu trữ và migration

Tất cả thay đổi dưới đây là migration **mới, additive**, không sửa migration đã áp dụng. Khi implement, lấy số tiếp theo sau migration lớn nhất lúc đó; snapshot hiện tại có tới `0125`. Tên đuôi được cố định để tìm kiếm, số prefix được phân bổ khi bắt đầu task.

| Thay đổi | Trường/chỉ mục tối thiểu |
|---|---|
| `messages` | `client_message_id`, `payload_fingerprint`, `ingress_source`, `automation_eligible`, `send_started_at`, `delivery_error_code`; giữ status/external ID hiện có |
| `pancake_webhook_receipts` | ID, tenant/page, receipt key, payload encrypted, received time, processing status, error code; unique receipt key theo phạm vi |
| `pancake_sync_checkpoints` | Tenant/inbox, job kind, scan anchor, conversation cursor, current thread, message cursor, status, counts, updated time; unique tenant/inbox/job kind |
| `message_attachments` | ID, tenant/message, external ID, kind, file name, MIME, size, object key/source locator, availability; không dùng URL hết hạn làm định danh |
| `inbox_attachment_uploads` | ID, tenant/inbox/uploader, object key, MIME/size, expires time, claimed message; kiểm tra quyền và upload chưa được dùng |

Migration suffix dự kiến: `_webhook_message_delivery.sql`, `_pancake_sync_checkpoints.sql`, `_inbox_message_attachments.sql`. EF mapping phải khớp DDL. Giữ cột `AttachmentUrl` cũ để đọc dữ liệu đã có trong giai đoạn chuyển đổi.

Trước khi thay index external ID: báo số row không map được conversation, kiểm tra trùng khóa mới và giữ nguyên nội dung/ID hiện có. Không tự xóa message để migration chạy qua. Nếu dữ liệu cũ cần sửa, tạo repair có báo cáo và review riêng trong task schema.

Checkpoint chỉ tiến sau khi trang dữ liệu và các outbox message liên quan đã commit. Mỗi inbox/job kind có lock bền vững hoặc Hangfire distributed lock; các host không được đồng thời chạy cùng một sync. Không dùng watermark toàn cục cho nhiều inbox.

## 6. HTTP, UI và media

| Hợp đồng | Hành vi |
|---|---|
| `POST /webhooks/pancake/{tenantSlug}` | Callback production, HMAC, durable accept, không yêu cầu session Sale |
| `POST /api/inbox/conversations/{id}/messages` | Nhận content/clientMessageId/attachmentIds; trả `202` với `MessageDto` có ID/status, hoặc lỗi chuẩn của dự án |
| `POST /api/inbox/conversations/{id}/messages/{messageId}/retry` | Hỗ trợ tin Sale được phép retry; giữ message/client key; chặn `outcome_unknown` chưa đối soát |
| `GET /api/inbox/conversations/{id}/messages?before={cursor}&limit=50` | Lấy trang từ mới về cũ; cursor `(SentAt, Id)` ổn định, limit tối đa 100, UI render tăng dần |
| `POST /api/admin/inboxes/{inboxId}/history-sync` | Enqueue history job, trả ID/status; quyền `admin:inboxes`, không chạy đồng bộ trong HTTP |
| `GET /api/admin/inboxes/{inboxId}/history-sync` | Tiến độ/cursor status/count/error code đã sanitize |
| `POST /api/inbox/channels/{inboxId}/attachments` | Multipart upload ảnh/file, trả upload ID và metadata; quyền inbox trước khi ghi object |
| `GET /api/inbox/attachments/{attachmentId}` | Kiểm tra quyền rồi cấp truy cập ngắn hạn hoặc stream file; không công khai bucket |

Chi tiết hội thoại chuyển sang metadata + tối đa trang 50 tin mới nhất; `useInboxRealtime` dùng cùng cache phân trang với endpoint messages. Khi thay response, cập nhật API + Contracts + frontend trong cùng batch phát hành.

Media dùng MinIO SDK/cấu hình có sẵn; đặt code inbox storage dưới Infrastructure, không buộc SharedKernel phụ thuộc `Agents.Core.Docs.IDocumentStorage`. Tận dụng cách cấu hình đang có, dùng object key theo tenant/inbox và URL truy cập được làm mới.

Mặc định phase: ảnh JPEG/PNG/WebP tối đa 10 MiB; file PDF/TXT/DOCX/XLSX tối đa 20 MiB, giới hạn thực tế là min với giới hạn provider. Kiểm tra MIME, extension và nội dung cơ bản, không tin file name từ client; tên tải xuống được sanitize. URL tải từ provider phải HTTPS, allowlist host cấu hình, chặn private/link-local/loopback và redirect ra ngoài allowlist, giới hạn timeout/size khi stream.

Payload nhiều attachment được giữ dưới **một** message. Tin chỉ có ảnh/file vẫn được ingest. Media chưa tải được có trạng thái pending/unavailable và retry có giới hạn, không làm mất tin văn bản. Không lấy URL có chữ ký đưa vào log. Upload chưa dùng được dọn sau 24 giờ; retention media gắn với quyền và chính sách message.

Capability gửi media được xác định theo platform/adapter, backend cũng kiểm tra. UI ẩn thao tác không hỗ trợ; không giả gửi file thành text URL. Giai đoạn này đảm bảo text + ảnh/file ở kênh hỗ trợ; video/audio/sticker/reaction/thu hồi/read receipt là mở rộng theo capability, không mặc định được hỗ trợ trên mọi kênh.

## 7. Tiêu chí nghiệm thu SDD

| ID | Điều kiện và kết quả phải đạt |
|---|---|
| WH-01 | WHEN có webhook hợp lệ THE SYSTEM SHALL ghi receipt/outbox trước ACK; restart sau ACK vẫn xử lý được |
| WH-02 | WHEN thiếu/sai chữ ký THE SYSTEM SHALL trả 401 trước deserialize và không ghi business message |
| WH-03 | WHEN webhook, retry queue và reconciliation cùng mang một tin THE SYSTEM SHALL lưu một message duy nhất |
| WH-04 | WHEN Sale gửi THE SYSTEM SHALL giữ tin và trạng thái bền vững trước gọi provider; request lặp không gửi thêm |
| WH-05 | WHEN kết quả gửi chưa rõ THE SYSTEM SHALL hiện `outcome_unknown`, chặn retry mù và cho đối soát |
| WH-06 | WHEN có echo THE SYSTEM SHALL ghép đúng tin đã gửi kể cả echo đến trước response; không lẫn danh tính khách |
| WH-07 | WHEN SignalR reconnect THE SYSTEM SHALL tải bù từ DB, cập nhật list/count/detail và không tạo bong bóng trùng |
| WH-08 | WHEN nhập lịch sử THE SYSTEM SHALL đi đủ trang, resume theo checkpoint, không auto-reply/đổi unread live |
| WH-09 | WHEN cuộn lịch sử THE SYSTEM SHALL dùng cursor ổn định, không bỏ/trùng tin cùng timestamp |
| WH-10 | WHEN nhận media-only THE SYSTEM SHALL lưu message/attachments và hiển thị đúng quyền |
| WH-11 | WHEN Sale gửi media THE SYSTEM SHALL kiểm tra capability/quyền/size và theo cùng trạng thái gửi an toàn |
| WH-12 | WHEN thiếu quyền tenant/inbox THE SYSTEM SHALL từ chối HTTP/hub/file/job tương ứng |
| WH-13 | WHEN `Demo:Mode=false` THE SYSTEM SHALL chạy webhook production; passive candidate không chạy side effect |
| WH-14 | WHEN phase hoàn tất THE SYSTEM SHALL không đăng ký `PancakePollingService`; reconciliation chạy theo lịch riêng |
| WH-15 | WHILE dùng topology phase hiện tại THE SYSTEM SHALL chỉ có một API active phục vụ Hub, dùng SignalR/Redis bridge hiện có và không cấu hình Redis Backplane/Redis Streams |

Mục tiêu đo trong môi trường kiểm thử tải đại diện: ACK webhook p95 < 1 giây khi SQL hoạt động; từ message commit tới UI đang kết nối p95 < 2 giây; không còn nhịp chờ cố định 10 giây của vòng đọc tin. Độ trễ provider và backpressure phải đo/báo riêng, không coi các mốc này là SLA end-to-end của Zalo/Messenger.

Options mới, khai báo ở cấu hình mẫu và bind cùng cách trên API/AgentService:

```json
{
  "Messaging": { "Outbox": { "QueryDelayMilliseconds": 1000 } },
  "Channels": {
    "Pancake": {
      "ReconciliationCron": "*/5 * * * *",
      "ReconciliationOverlapMinutes": 15,
      "SendingTimeoutSeconds": 30,
      "SendingStaleAfterSeconds": 60
    }
  }
}
```

Giới hạn option phải được validate lúc startup: delay/overlap/timeout dương, stale threshold lớn hơn timeout; không cho cron rỗng. Khi host passive, options vẫn bind được nhưng job/consumer không chạy.

---

## 8. Phase Webhook — batch và phụ thuộc

Bảng sau là parent phases kỹ thuật. Giao việc thực tế theo WH-00..22 tại [TASKS](TASKS.md); cách gom task theo phiên/batch và baseline dùng chung Lead nằm ở [IMPLEMENTATION-BATCHES](../IMPLEMENTATION-BATCHES.md). Parent không DONE chỉ vì một task con xong.

| Batch | Tasks | Kết quả tích hợp | Phụ thuộc |
|---|---|---|---|
| A — Chat văn bản | WH-T01 → WH-T06 | Webhook bền vững, gửi text an toàn, SignalR reconnect và dedup | Theo thứ tự; schema/contracts cùng code sử dụng |
| B — Lịch sử và đối soát | WH-T07 → WH-T09 | Phân trang, checkpoint, bù tin, UI lịch sử; xóa poller cũ | A; T07 trước T08, T09 chốt cả A+B |
| C — Ảnh/file | WH-T10 → WH-T12 | Nhận/gửi media và UI/capability | A+B; T10 trước T11/T12 |
| D — Phát hành | WH-T13 | Regression, release bundle, runbook, deploy/smoke/rollback | A+B+C hoàn tất |

Task có thể có commit riêng để review; **đơn vị phát hành là batch tích hợp**, không deploy nửa schema/nửa frontend hoặc xóa đường cũ trước khi đường mới hoàn tất. Bản lên VPS dự kiến chứa đủ A+B+C, qua gate D.

### Chu trình bắt buộc cho từng task

- [ ] Viết regression/contract test theo case cụ thể của task; xác nhận RED là thiếu hành vi, không phải môi trường hỏng.
- [ ] Implement đúng files/interfaces đã nêu, dùng dependency hiện có.
- [ ] Chạy test được chỉ định, xác nhận GREEN; schema/transaction/unique key phải dùng SQL Server thực.
- [ ] Review đường gọi và compatibility; lưu command, exit code, số test, commit trong bảng bằng chứng ở phần 12.
- [ ] Commit riêng các file của task theo conventional commit có scope `webhook`; không stage thay đổi ngoài phase.

### WH-T01 — Chuẩn hóa hợp đồng và mapping dùng chung

**Files:** sửa `src/shared/Clawbot.SharedKernel/Channels/ChannelInboundMessageReceived.cs`, `ChannelMessage.cs`; tạo các record mới của §4.1 ở cùng thư mục. Tạo `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeMessageNormalizer.cs`, `PancakeConversationClient.cs`; sửa `PancakeChannelAdapter.cs` và DI.

**Tests:** tạo `tests/Clawbot.Infrastructure.Tests/PancakeMessageNormalizerTests.cs`, `PancakeConversationClientTests.cs`, `tests/Clawbot.SharedKernel.Tests/Channels/ChannelInboundMessageContractTests.cs`; cập nhật `PancakeChannelAdapterTests.cs`.

**Consumes:** inbox active thuộc tenant, platform/page đã lưu. **Produces:** contracts §4.1 và mapping dùng chung cho webhook/history/reconciliation.

- [ ] Thêm Source optional, event records, kết quả page; giữ deserialize được event queue cũ.
- [ ] Tách logic sender/conversation/avatar/media có giá trị từ poller sang normalizer, cập nhật caller trước khi xóa file cũ ở T09.
- [ ] Resolve platform từ inbox; page ID thuần số của inbox Zalo vẫn thành `zalo`; page không thuộc tenant bị từ chối, không fallback tenant/demo.
- [ ] Client gom đọc API, lỗi HTTP và lỗi `success:false` trong HTTP 200; không log URL có token, không tự follow redirect chứa credential.
- [ ] Test đầu vào cùng tin từ webhook/API cho cùng thread/sender/external ID; owner không ghi đè contact, hai tin giống text khác ID vẫn khác nhau; response nhiều trang trả cursor thật, cursor lặp báo stalled.

Contract test cần thêm cho queue payload cũ, đặt trong class xUnit với các `using` của SharedKernel/Channels và `System.Text.Json`:

```csharp
[Fact]
public void Deserialize_QueuedMessageWithoutSource_PreservesLegacyBehavior()
{
    var tenantId = Guid.NewGuid();
    var message = new ChannelMessage(
        "zalo", "page-test:thread-test", "customer-test", "hello",
        DateTimeOffset.Parse("2026-10-17T00:00:00Z"),
        new Dictionary<string, string> { ["external_message_id"] = "message-test" });
    var oldPayload = JsonSerializer.Serialize(new { TenantId = tenantId, Message = message });

    var restored = JsonSerializer.Deserialize<ChannelInboundMessageReceived>(oldPayload);

    Assert.NotNull(restored);
    Assert.Equal(tenantId, restored.TenantId);
    Assert.Equal("legacy", restored.Source);
    Assert.Equal("message-test", restored.Message.Metadata["external_message_id"]);
}
```

**Commit:** `refactor(webhook): normalize Pancake message contracts`.

### WH-T02 — Schema, dedup transaction và receipt/outbox

**Files:** tạo migration `_webhook_message_delivery.sql`; sửa `src/shared/Clawbot.Domain/Conversations/Message.cs`, `src/shared/Clawbot.Infrastructure/Persistence/AppDbContext.cs`, `Persistence/Configurations/DomainModelConfigurations.cs`, `Channels/ChannelMessageIngestor.cs`; tạo receipt entity/configuration dưới `Clawbot.Domain/Channels` và `Infrastructure/Persistence/Configurations`.

**Tests:** tạo `tests/Clawbot.Infrastructure.Tests/WebhookMessagePersistenceSqlServerTests.cs`; cập nhật migration contract tests hiện có theo quy ước runner.

**Consumes:** T01, schema messages hiện hành. **Produces:** các khóa §4.3, durable receipt và message eligibility dùng cho T03/T04/T07.

- [ ] Viết migration additive và EF mappings khớp §5; thay index cũ có kiểm tra dữ liệu, không sửa migration 0023.
- [ ] Ghi receipt + outbox bằng cùng scoped DbContext/transaction; rollback phải không để receipt mồ côi hoặc event không có receipt.
- [ ] Dedup theo conversation đã resolve và unique constraint; xử lý SQL unique-key race thành dedup đúng khóa.
- [ ] Thêm request key/payload fingerprint để cùng key khác payload trả conflict; dữ liệu cũ nullable/default giữ khả năng đọc.
- [ ] SQL test hai transaction đồng thời cùng message → một row; cùng external ID ở hai conversation → hai row; cùng client key hai request → một message; rollback receipt → zero outbox.

Ví dụ invariant SQL dùng trong test transaction (tham số do test bind):

```sql
SELECT COUNT_BIG(*) FROM messages
WHERE tenant_id = @tenant AND conversation_id = @conversation
  AND external_message_id = @external_id;
-- Assert = 1 sau hai consumer cạnh tranh; không chỉ test EF InMemory.
```

**Commit:** `feat(webhook): persist receipts and scoped message identity`.

### WH-T03 — Tiếp nhận webhook và xử lý qua queue

**Files:** tạo `src/api/Clawbot.Api/Services/PancakeWebhookService.cs`, `src/shared/Clawbot.Infrastructure/Messaging/PancakeWebhookConsumer.cs`, `InboxMessageCommittedConsumer.cs`, `ChannelAutomationRequestedConsumer.cs`; sửa `Endpoints/WebhookEndpoints.cs`, API `Program.cs`, Infrastructure `DependencyInjection.cs`, `ChannelInboundMessageConsumer.cs`, Gateway `appsettings.json`, `Middleware/PancakeHmacMiddleware.cs` và cấu hình Gateway liên quan.

**Tests:** cập nhật `tests/Clawbot.Api.Tests/Integration/WebhookEndpointsTests.cs`; tạo `tests/Clawbot.Infrastructure.Tests/PancakeWebhookConsumerTests.cs`, `tests/Clawbot.Api.Tests/Services/PancakeWebhookRegistrationTests.cs`; bổ sung case vào bộ test Gateway hiện có.

**Consumes:** T01/T02. **Produces:** endpoint durable §3.1, queue receipt → normalized message, notification sau commit.

- [ ] Sửa route thành `/webhooks/pancake/{tenantSlug}`; HMAC tenant/header/encoding tại Gateway và API phải thống nhất; giới hạn body 1 MiB, vượt trả 413.
- [ ] Endpoint chỉ gọi `AcceptAsync`, ghi receipt/outbox và trả 200 sau commit; DB down → 503; payload unsupported được lưu chẩn đoán đã sanitize.
- [ ] Consumer receipt resolve inbox và publish `ChannelInboundMessageReceived(..., Source: "webhook")`; đánh dấu receipt processed cùng transaction/outbox.
- [ ] Dùng EF consumer outbox/inbox đúng scope để commit ingest và `InboxMessageCommitted` cùng nhau; notifier chạy sau commit. Giữ comment processing và AI live, phân biệt echo/eligibility.
- [ ] Tách việc ingest bền vững khỏi các side effect sau commit: notification đi qua committed-event consumer; publish `ChannelAutomationRequested` trong transaction trước khi gọi debounce/Hangfire ở consumer intent. Lỗi/redelivery không làm mất automation intent vì business message đã bị dedup. Resumer/job vẫn kiểm tra eligibility và trạng thái handover lúc thực thi.
- [ ] Notification consumer gọi `IInboxNotifier` theo host ở §3.3: API trực tiếp SignalR, AgentService qua Redis bridge. Kiểm tra cùng một delivery không đi hai đường, Redis mất kết nối không mất SQL/intent, redelivery không nhân bubble; không thêm backplane/Streams.
- [ ] Chuyển outbox QueryDelay từ 10 giây sang option mặc định 1 giây; giữ single-conversation ordering, retry transient 1/5/15 giây và error queue có quan sát.
- [ ] Test chữ ký valid/invalid/missing và route khác; ACK khi broker tạm ngừng vẫn có outbox; restart sau ACK cuối cùng có một message; passive không consume, Demo false không tắt webhook.

**Commit:** `feat(webhook): accept and queue production Pancake events`.

### WH-T04 — Gửi text bền vững và đối soát echo

**Files:** sửa `src/api/Clawbot.Api/Endpoints/InboxEndpoints.cs`, `src/api/Clawbot.Api.Contracts/Inbox/InboxDtos.cs`, `src/api/Clawbot.Api/Services/FailedMessageRetryService.cs`, `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeChannelAdapter.cs`; tạo `src/shared/Clawbot.Infrastructure/Messaging/ChannelOutboundMessageConsumer.cs` và cấu hình DI; dùng state methods trên `Message` từ T02.

**Tests:** tạo `tests/Clawbot.Infrastructure.Tests/ChannelOutboundMessageConsumerTests.cs`; cập nhật `tests/Clawbot.Api.Tests/Integration/InboxEndpointsTests.cs`; thêm SQL test claim/race vào T02 test project.

**Consumes:** T02/T03 và provider adapter hiện có. **Produces:** POST 202, trạng thái §4.2, retry Sale an toàn và ExternalMessageId để dedup echo.

- [ ] Persist pending message + outbound command trước POST; trả DTO thực có `Status`, không default thành sent.
- [ ] Consumer claim nguyên tử `pending_send -> sending`; command lặp không gửi lại. Bắt đầu với một consumer xử lý outbound tuần tự, đo queue lag; không tăng concurrency làm đảo thứ tự hội thoại.
- [ ] Commit claim trước network call; timeout gửi tối đa 30 giây, `sending` quá 60 giây thuộc diện đối soát. Không đặt claim trong transaction bị rollback theo provider call rồi để redelivery gửi lại. Khi deploy/restart, drain consumer; các claim chưa hoàn tất được giữ cho reconciliation.
- [ ] Phân biệt rejection và ambiguous delivery; consumer retry delivery command không được lặp non-idempotent POST đã claim. `sending` hết thời hạn sau restart chuyển sang đối soát.
- [ ] Mở retry cho message Sale có quyền và đã xác định thất bại; cùng message/client key; click đôi chỉ có một claim.
- [ ] Hợp nhất owner echo đến sớm/muộn; lưu correlation nếu có. Nếu thiếu bằng chứng ghép chính xác thì giữ kết quả chưa rõ và báo đối soát, không loại tin chỉ vì trùng text.
- [ ] Giữ handover hiện có; pause AI phải commit cùng yêu cầu Sale để tránh AI gửi xen trong lúc request đang pending.
- [ ] Test provider nhận nhưng response timeout → unknown, zero POST lần hai; DB fail trước commit → zero POST; echo trước response → một row; request key conflict → 409.

Thuật toán claim cần được hiện thực và test trên SQL Server:

```text
UPDATE message SET status='sending', send_started_at=now
WHERE tenant/message match AND status='pending_send';
affected=0 => không gọi provider;
affected=1 => gọi provider một lần rồi lưu sent/failed/unknown;
crash sau claim => reconciliation, không tự POST lại.
```

**Commit:** `feat(webhook): persist and reconcile sale message delivery`.

### WH-T05 — UI gửi tin, SignalR và reconnect

**Files:** sửa `src/frontend/clawbot-web/src/shared/api/inbox.ts`, `features/conversations/ConversationsPage.tsx`, `useInboxRealtime.ts`, `inboxRealtimeCache.ts`; sửa `src/api/Clawbot.Api/Hubs/InboxHub.cs`, `SignalRInboxNotifier.cs`, `RedisInboxEventRelay.cs` nếu cần cho event contract/quyền.

**Tests:** tạo `src/frontend/clawbot-web/e2e/inbox-webhook-realtime.spec.ts`; mở rộng `e2e/inbox-realtime-cache.spec.ts`.

**Consumes:** POST 202 và message/status/conversation events của T03/T04. **Produces:** UI hiển thị trạng thái thật, reconnect lấy bù và nhiều tab nhất quán.

- [ ] Tạo clientMessageId khi submit, reconcile optimistic bubble với message ID trả về; failed request giữ draft/key để kiểm tra lại kết quả.
- [ ] Render pending/sending/sent/failed/unknown đúng DTO; retry Sale theo điều kiện backend; không dùng thông báo đã gửi cho response pending.
- [ ] `onreconnected` và load trang refetch list/count/detail; initial `.start()` thất bại có retry backoff giới hạn và nút thử lại. Hủy timer/request khi logout/unmount.
- [ ] Merge tin/status theo ID/client key; sự kiện tới trước HTTP response không thêm bubble đôi; không để callback gửi tin ghi nhầm hội thoại sau khi Sale đổi selection.
- [ ] Test hai tab, mất mạng giữa gửi, reconnect sau 60 giây, token refresh, user đổi inbox/quyền và event sau logout; user không có inbox không được tự join nhóm admin.
- [ ] Kiểm thử một API với cả đường notifier tại API và AgentService → Redis bridge → API, hai Sale/hai page và duplicate delivery. Redis/API relay gián đoạn rồi phục hồi: SQL/Lead vẫn tiến triển, UI reconnect/refetch lấy đủ tin và giữ đúng quyền; không hứa replay Pub/Sub.

**Commit:** `feat(webhook): reconnect and reconcile sale inbox UI`.

### WH-T06 — Gate tích hợp chat văn bản

**Files:** tạo `tests/Clawbot.Api.Tests/Integration/WebhookChatFlowTests.cs`; hoàn thiện fixture SQL/RabbitMQ/Redis hiện có, `e2e/inbox-webhook-realtime.spec.ts`; cập nhật test host để test selection không tự boot infrastructure ngoài fixture.

**Consumes:** T01–T05. **Produces:** bằng chứng batch A đủ điều kiện tích hợp với lịch sử/media.

- [ ] Test callback → receipt/outbox → consumer → message → SignalR và Sale gửi → provider fake → status/echo.
- [ ] Dừng broker sau ACK rồi khởi động lại; assert eventual one message, zero duplicates, không mất receipt.
- [ ] Fault injection ở trước/sau DB commit và trước/sau provider POST; assert theo §4.2, không chỉ HTTP status.
- [ ] Kiểm tra automation owner/live và handover, scope tenant/inbox, route HMAC và passive startup.
- [ ] Ghi latency ACK, outbox backlog, commit→UI; test không phải chờ nhịp 10 giây cố định. Báo giới hạn của outbound consumer tuần tự bằng số đo tải.
- [ ] Xác minh WH-15 trên một API active; fault test Redis bridge outage và đo profile 20 tab tại TRAFFIC, không dùng fixture nhiều API/backplane thay cho topology đã chốt.

**Commit:** `test(webhook): cover durable two-way text chat`.

### WH-T07 — History sync phân trang và checkpoint

**Files:** tạo migration `_pancake_sync_checkpoints.sql`, domain/config checkpoint; tạo `src/shared/Clawbot.Infrastructure/Jobs/PancakeHistorySyncJob.cs`, sửa `Jobs/HangfireModule.cs`; tạo `src/api/Clawbot.Api/Endpoints/InboxHistorySyncEndpoints.cs`, DTO trong `Clawbot.Api.Contracts/Inbox`; đăng ký API routes/DI.

**Tests:** tạo `tests/Clawbot.Infrastructure.Tests/PancakeHistorySyncJobTests.cs`, `tests/Clawbot.Api.Tests/Integration/InboxHistorySyncEndpointsTests.cs`; bổ sung test SQL checkpoint/outbox.

**Consumes:** T01 provider pages, T02 identity/eligibility. **Produces:** history endpoints §6, job có thể resume và sự kiện `Source="history"`.

- [ ] Duyệt tất cả trang hội thoại và trang tin từng hội thoại, không giữ `per_page=50/limit=50` như giới hạn tổng.
- [ ] Lưu scan anchor/cursor hiện tại và công việc outbox cùng transaction; crash trước commit đọc lại trang, dedup bảo vệ.
- [ ] Lock theo inbox, có cancel/resume, cursor lặp phải báo stalled; 429 dùng Retry-After/backoff, 5xx retry giới hạn, auth rejected dừng job và giữ checkpoint.
- [ ] History không tăng unread hoặc phát thông báo live, không kích hoạt mọi đường AI/auto-comment/DM kể cả resumer/sweep; LastMessageAt chỉ tiến bằng max.
- [ ] Test dữ liệu 120 hội thoại × 130 tin, nhiều trang rỗng/cursor cuối, tin cùng timestamp, restart giữa trang; kết quả đủ 15.600 external message IDs duy nhất, provider POST count = 0.

**Commit:** `feat(webhook): backfill message history with checkpoints`.

### WH-T08 — UI và endpoint phân trang lịch sử

**Files:** sửa `src/api/Clawbot.Api/Endpoints/InboxEndpoints.cs`, `src/api/Clawbot.Api.Contracts/Inbox/InboxDtos.cs`, frontend `shared/api/inbox.ts`, `features/conversations/ConversationsPage.tsx`, `useInboxRealtime.ts`; tạo `features/conversations/MessageTimeline.tsx` khi tách phần render/tải trang.

**Tests:** cập nhật `tests/Clawbot.Api.Tests/Integration/InboxEndpointsTests.cs`; tạo `src/frontend/clawbot-web/e2e/inbox-history-pagination.spec.ts`.

**Consumes:** MessageCursorPage và lịch sử T07. **Produces:** tải 50 tin đầu, cuộn lên tải thêm, realtime không làm hỏng cursor/cache.

- [ ] Query messages riêng, keyset `(SentAt, Id)` và limit 1..100; kiểm tra scope trước query. Chi tiết hội thoại không Include toàn bộ messages.
- [ ] UI infinite query dùng cursor, merge theo ID, render tăng dần; giữ vị trí cuộn khi prepend tin cũ và khi tin live tới.
- [ ] Reconnect tải lại trang mới nhất và invalidate cursor cache có thể stale; đổi hội thoại không lẫn trang/cache.
- [ ] Test 10.000 tin, 100 tin có cùng timestamp, thêm tin mới khi cuộn trang 3; duyệt hết không thiếu/trùng, response đầu tối đa 50 tin.

**Commit:** `feat(webhook): paginate conversation message history`.

### WH-T09 — Đối soát định kỳ và loại bỏ poller cũ

**Files:** tạo `src/shared/Clawbot.Infrastructure/Jobs/PancakeReconciliationJob.cs`; sửa `Jobs/HangfireModule.cs`, DI và API `Program.cs`; xóa `src/api/Clawbot.Api/Services/PancakePollingService.cs`, hai test poller cũ sau chuyển coverage. Tạo `tests/Clawbot.Infrastructure.Tests/PancakeReconciliationJobTests.cs`, cập nhật webhook registration tests và tài liệu vận hành hiện hành có nhắc poller.

**Consumes:** T01/T07 provider client/checkpoint, T04 unknown sends. **Produces:** lịch 5 phút/overlap 15 phút, bù dữ liệu và runtime không còn poller.

- [ ] Quét đủ trang trong cửa sổ theo từng inbox, checkpoint chỉ tiến khi scan sạch; một inbox lỗi không đẩy watermark inbox đó hoặc chặn inbox khác.
- [ ] Ingest thiếu với `Source="reconciliation"`; owner echo dùng chung dedup, không tự gửi AI cho tin cũ.
- [ ] Đối soát `sending` quá hạn/`outcome_unknown`: xác nhận bằng external/correlation ID khi có; không tìm thấy trong trang giới hạn chưa đủ để kết luận chưa gửi.
- [ ] Chuyển mapping/test còn hữu ích, xóa poller/registration/dependency demo chỉ do poller dùng; giữ thành phần demo có caller khác.
- [ ] Test overlap chạy lặp, outage dài phải tiếp tục từ checkpoint cũ chứ không bỏ khoảng trống; passive không schedule/execute; Demo false hoạt động.
- [ ] Chạy tìm kiếm dưới đây: runtime/tests không còn tên cũ; lịch sử docs được phép giữ. Kiểm tra không còn vòng đọc mỗi 10 giây.

```powershell
rg -n 'PancakePollingService|PancakePollingRegistration' src tests
```

**Commit:** `refactor(webhook): replace polling host with reconciliation jobs`.

### WH-T10 — Schema attachments và nhận media-only

**Files:** tạo migration `_inbox_message_attachments.sql`, entity/mapping `MessageAttachment`, `InboxAttachmentUpload`; sửa `ChannelMessage.cs`, `PancakeMessageNormalizer.cs`, `PancakeChannelAdapter.cs`, `ChannelMessageIngestor.cs`, `MessageDto` và `AppDbContext`.

**Tests:** bổ sung vào `PancakeMessageNormalizerTests.cs`, `PancakeChannelAdapterTests.cs`; tạo `tests/Clawbot.Infrastructure.Tests/MessageAttachmentPersistenceTests.cs`.

**Consumes:** T01 normalized attachment, T02 dedup, T07 history. **Produces:** message có 0..n attachments, tương thích dữ liệu AttachmentUrl cũ.

- [ ] Parser chấp nhận message có text hoặc attachment; không sinh text giả để vượt điều kiện bỏ tin.
- [ ] Mapping giữ external attachment IDs, MIME/kind/name/size và sender/conversation chính xác; nhiều file cùng message chỉ tạo một message.
- [ ] Persist attachments trong transaction ingest; replay/history/webhook không tạo attachment đôi; message media-only có preview phù hợp trong danh sách.
- [ ] SQL test media-only, text+2 ảnh, file không có tên, unknown media type, receipt lặp; assert attachment count và zero automation cho backfill.

**Commit:** `feat(webhook): ingest attachment-only channel messages`.

### WH-T11 — Lưu trữ và gửi ảnh/file

**Files:** tạo `src/shared/Clawbot.Infrastructure/Channels/InboxAttachmentStorage.cs`, `src/api/Clawbot.Api/Endpoints/InboxAttachmentEndpoints.cs`, `src/shared/Clawbot.Infrastructure/Jobs/InboxAttachmentCleanupJob.cs`; sửa API routes/DI, contracts, outbound consumer và adapter theo capability, retention jobs liên quan.

**Tests:** tạo `tests/Clawbot.Api.Tests/Integration/InboxAttachmentEndpointsTests.cs`, `tests/Clawbot.Infrastructure.Tests/InboxAttachmentStorageTests.cs`; mở rộng outbound consumer tests.

**Consumes:** T10 schema + MinIO SDK hiện có + delivery T04. **Produces:** upload IDs, download có quyền, outbound media dùng chung state machine.

- [ ] Implement endpoint upload/download §6 và các giới hạn size/MIME, kiểm tra owner/tenant/inbox của attachment ID trước gửi.
- [ ] Stream media inbound với giới hạn SSRF/redirect/size §6; lưu object key, refresh quyền truy cập thay vì lưu URL hết hạn làm khóa.
- [ ] Adapter gửi media chỉ với capability hỗ trợ; classify rejection/unknown như text; unsupported trả lỗi rõ trước provider POST.
- [ ] Cleanup upload chưa dùng và retention attachment, không xóa object đang được message hợp lệ tham chiếu.
- [ ] Test file quá lớn, MIME giả, URL private/redirect nội bộ, attachment tenant khác, URL hết hạn được cấp lại, provider lỗi giữa upload/send; zero credential/PII trong logs.

**Commit:** `feat(webhook): store and deliver inbox images and files`.

### WH-T12 — UI media, capability và trạng thái kết nối

**Files:** sửa frontend `shared/api/inbox.ts`, `features/conversations/ConversationsPage.tsx`, `MessageTimeline.tsx`; tạo `features/conversations/MessageAttachments.tsx`, `AttachmentComposer.tsx`; mở rộng channel capability DTO/endpoint đang có thay vì endpoint rời nếu đã đáp ứng.

**Tests:** tạo `src/frontend/clawbot-web/e2e/inbox-media-chat.spec.ts`; mở rộng text/reconnect E2E.

**Consumes:** T10 DTO và T11 upload/send capability. **Produces:** preview ảnh/file, tiến độ upload, pending/send failure/unknown đúng trạng thái.

- [ ] Composer chọn ảnh/file, preview, hủy trước gửi, validate giới hạn; content có thể rỗng nếu có attachment hợp lệ.
- [ ] Chỉ clear draft/attachment khi server đã nhận command; giữ client key cho retry, tránh gửi lại file khi HTTP response bị mất.
- [ ] Render nhiều attachment, download có quyền, pending/unavailable và retry tải; giữ fallback AttachmentUrl cho tin cũ.
- [ ] Ẩn capability chưa hỗ trợ, không hiện delivered/read/typing khách nếu chưa có sự kiện; trạng thái kết nối hiển thị rõ khi chưa cập nhật.
- [ ] E2E nhận ảnh không text, gửi PDF, gửi text+ảnh, provider từ chối file, reconnect sau upload; assert một message, đúng số file, không gửi đôi.

**Commit:** `feat(webhook): add image and file chat to sale inbox`.

### WH-T13 — Gate cuối và chuẩn bị phát hành VPS

**Files:** mở rộng `deploy/production/smoke.sh`, `deploy/ci/test-production-deployment.sh`, `deploy/production/README.md` khi contract thay đổi; cập nhật runtime options mẫu không có secret và test deployment/migration liên quan. Ghi bằng chứng vào §12 của file này.

**Consumes:** A+B+C hoàn tất. **Produces:** release ứng dụng nhất quán, schema có kiểm chứng, smoke/rollback runbook và báo cáo trước khi push/deploy.

- [ ] Chạy gate §9, review mapping SQL/EF, schema upgrade từ bản hiện hành, old queue payload, tenant scope và log redaction.
- [ ] Ghi commit SHA, image digests của API/Gateway/AgentService/Web và migration checksums; đối chiếu release đang chạy lúc triển khai, tránh đưa thay đổi local ngoài phase vào image.
- [ ] Kiểm tra cả API và AgentService vì cùng đăng ký shared consumer; đảm bảo cùng version contract, không chạy hai phiên bản hiểu trạng thái khác nhau trong lúc chuyển đổi.
- [ ] Dùng pipeline release hiện có §10; candidate passive không side effect. Chuẩn bị metrics receipt/error queue/outbox lag/unknown sends/checkpoint age, không đưa nội dung khách vào log.
- [ ] Manifest/runbook ghi một API active nhận traffic/hub, hai đường notifier theo host và Redis bridge; không có cấu hình backplane/Streams. Kiểm tra giới hạn topology theo RFC-003 trước promote.
- [ ] Thực hiện smoke §10 ở môi trường test trước; ghi rõ kiểm tra nào dùng fake/provider sandbox và giới hạn của bằng chứng.
- [ ] Chỉ push/deploy trong phiên người dùng yêu cầu thực hiện; file plan hiện tại không kích hoạt thao tác phát hành.

**Commit:** `chore(webhook): prepare production rollout and recovery gates`.

## 9. Lệnh kiểm thử khi implement

Chạy từ root repository, dùng SDK .NET 8 của dự án. RED/GREEN phải lọc đúng task; dựng SQL Server/RabbitMQ/Redis/MinIO của test trước các integration suites. Test discovery không được tự kết nối DB production hoặc một local DB có dữ liệu người dùng.

```powershell
dotnet --version
dotnet build ClawBot.sln --no-restore
dotnet test tests/Clawbot.SharedKernel.Tests/Clawbot.SharedKernel.Tests.csproj --filter 'FullyQualifiedName~ChannelInboundMessageContractTests'
dotnet test tests/Clawbot.Infrastructure.Tests/Clawbot.Infrastructure.Tests.csproj --filter 'FullyQualifiedName~PancakeMessageNormalizerTests|FullyQualifiedName~PancakeConversationClientTests|FullyQualifiedName~WebhookMessagePersistenceSqlServerTests|FullyQualifiedName~PancakeWebhookConsumerTests|FullyQualifiedName~ChannelOutboundMessageConsumerTests|FullyQualifiedName~PancakeHistorySyncJobTests|FullyQualifiedName~PancakeReconciliationJobTests|FullyQualifiedName~MessageAttachmentPersistenceTests|FullyQualifiedName~InboxAttachmentStorageTests'
dotnet test tests/Clawbot.Api.Tests/Clawbot.Api.Tests.csproj --filter 'FullyQualifiedName~WebhookChatFlowTests|FullyQualifiedName~WebhookEndpointsTests|FullyQualifiedName~InboxEndpointsTests|FullyQualifiedName~InboxHistorySyncEndpointsTests|FullyQualifiedName~InboxAttachmentEndpointsTests|FullyQualifiedName~PancakeWebhookRegistrationTests'
dotnet format ClawBot.sln --verify-no-changes --no-restore
```

Frontend, trong `src/frontend/clawbot-web`:

```powershell
npm run build
npm run lint
npx playwright test e2e/inbox-realtime-cache.spec.ts e2e/inbox-webhook-realtime.spec.ts e2e/inbox-history-pagination.spec.ts e2e/inbox-media-chat.spec.ts --config=playwright.config.mjs
```

Nếu test host discovery boot toàn bộ infrastructure ngoài fixture, sửa fixture/registration test thuộc task thay vì chạy lặp suite đang treo hoặc bỏ qua gate. Full CI dùng môi trường integration đúng cấu hình; chạy các bộ test Gateway/HMAC, retention, AI handover, SQL migration và production deployment bị ảnh hưởng. Domain/Application phần thay đổi phải đạt coverage floor 80% theo constitution.

Mỗi task ghi tối thiểu một test đầu vào/lỗi cụ thể và số assertion về dữ liệu/provider call, không chỉ ghi “test pass”. Test SQL unique/race/rollback chạy SQL Server; mock/InMemory chỉ dùng cho mapping và HTTP giả.

## 10. Runbook triển khai sau khi implement

### 10.1. Chuẩn bị release

- [ ] So sánh branch/commit với manifest hiện hành và migration history trên VPS; nếu nền đã đổi, cập nhật kế hoạch migration/test trước build.
- [ ] Build/push immutable application images qua workflow hiện có; dùng `deploy/docker-compose.production.yml`, không dùng local compose để thay production.
- [ ] Cấu hình production `Demo:Mode=false`, startup mode active khi promote; outbox delay 1 giây, reconciliation mỗi 5 phút/overlap 15 phút và giới hạn media như §6.
- [ ] Xác minh đúng một API active phục vụ traffic/hub theo RFC-003; candidate passive không nhận người dùng, không cùng tham gia notifier. Giữ Redis/cache/bridge; không bật Redis Backplane hoặc Streams.
- [ ] Lưu candidate bundle theo `/etc/clawbot/releases/<release-id>` và tuân thủ lifecycle lock của installer; giữ nguyên credentials, volumes và shared infrastructure.

### 10.2. Thứ tự phát hành

1. Dùng `deploy/production/install-release.sh`/workflow hiện có để chuẩn bị candidate mà chưa đổi `current`.
2. Candidate passive qua health/readiness, không consume, schedule jobs hoặc gọi provider.
3. Quiesce các writer theo installer, backup SQL và `RESTORE VERIFYONLY`; giữ backup trước schema mutation.
4. Apply các migration mới bằng runner hiện có, kiểm tra schema/index/data counts và DDL/EF alignment.
5. Cập nhật đồng bộ API/Gateway/AgentService/Web; activate consumer/jobs ở release được chọn, không để poller cũ tiếp tục chạy song song.
6. Chạy smoke. Chỉ promote `current`/`previous` sau smoke thành công theo deployment contract.

### 10.3. Smoke sau phát hành

- [ ] Gateway route/HMAC đúng, API healthy, Demo endpoint không được mở do phase này.
- [ ] Webhook replay có chữ ký trong inbox test cô lập → một message; replay lần hai không thêm row.
- [ ] Dùng provider fake/sandbox cho smoke gửi tự động; thao tác gửi tới khách thật chỉ chạy khi đã có chỉ định rõ trong phiên deploy.
- [ ] Sale UI mở hai tab nhận message/status; disconnect/reconnect lấy lại dữ liệu, không bubble trùng.
- [ ] History job cho inbox test có checkpoint/resume, không gọi provider POST; reconciliation có lịch đúng và không chạy poller 10 giây.
- [ ] Media test có quyền, URL được cấp lại, không lộ bucket/credentials; logs không có nội dung khách/token.
- [ ] Queue/outbox backlog giảm sau restart, error queue và unknown-send có số đếm/đường xử lý rõ.

### 10.4. Rollback và khôi phục

Tuân thủ `deploy/production/README.md`: trước schema mutation có thể phục hồi ứng dụng cũ bằng cơ chế installer. Sau khi migration đã commit, installer hiện **không tự rollback binary**; dùng quy trình restore backup đã xác minh hoặc bản forward fix tương thích. Không bypass schema marker vì thấy migration additive.

Nếu production đã nhận tin sau backup, ưu tiên forward fix/quiesce và giữ receipt/outbox/checkpoint để replay. Restore backup có nguy cơ mất các write sau backup; phải báo phạm vi dữ liệu và kế hoạch đối soát trước khi chọn restore. Không xóa queue, receipt, unknown-send hoặc checkpoint để làm release trông healthy.

## 11. Definition of Done — toàn Phase Webhook

- [ ] WH-01…WH-15 có bằng chứng; A+B+C đã kiểm thử cùng nhau.
- [ ] Runtime không còn file/type/registration `PancakePollingService`; có `PancakeWebhookService` đúng trách nhiệm và sync/reconciliation jobs riêng.
- [ ] Sale chat text hai chiều trên UI; mất mạng, gửi timeout, echo/replay không gây mất hoặc gửi lặp do retry mù.
- [ ] Lịch sử đi đủ trang trong phạm vi API cho phép, resume được, không kích hoạt automation ngoài ý muốn.
- [ ] UI phân trang, media-only được nhận, ảnh/file được gửi ở kênh có capability; trạng thái không hỗ trợ thể hiện đúng.
- [ ] Không vượt quyền tenant/inbox hoặc hiển thị thông tin khách/admin sai; retention có xử lý receipt/media.
- [ ] Test/build/lint/format/migration gates đạt, không tự tuyên bố đầy đủ dữ liệu từ một trang API.
- [ ] Commit, manifest, image digests, backup/migration/smoke/rollback evidence được ghi; working tree ngoài phase được bảo toàn.
- [ ] Sau phiên deploy được yêu cầu: current release healthy, gateway/hub hoạt động và các metric không báo backlog/error bị bỏ quên.

## 12. Bảng theo dõi và bằng chứng

Điền khi thực hiện; trạng thái lúc lập kế hoạch là chưa chạy. Không đổi checkbox thành hoàn tất chỉ vì đã viết tài liệu hoặc tạo test file.

| Task | Trạng thái | Commit | RED/GREEN và dữ liệu kiểm tra |
|---|---|---|---|
| WH-T01 | PARTIAL — local foundation26/11 | Uncommitted | WA-LOCAL-HANDOFF/VERIFICATION: normalizer/read client và regression; chưa vendor/production gates, chưa callback integration |
| WH-T02 | PARTIAL — local persistence26/11 DONE | Uncommitted | WH04-LOCAL-HANDOFF/VERIFICATION; real SQL race/replay/rollback/retention and request keys. Official WH-04/parent gates remain open. |
| WH-T03 | PARTIAL — WH-06 acceptance and WH-07 subscribers DONE local27/11 | Uncommitted | WH06-ACCEPTANCE and WH07-LOCAL handoffs/manifests: durable ingress plus separate committed/Lead/automation subscribers, SQL schedule/claim, bounded relay, real crash/replay and measured local timing. Vendor/auth/gateway/production gates remain open. |
| WH-T04 | Chưa thực hiện | Chưa có | Chưa chạy |
| WH-T05 | Chưa thực hiện | Chưa có | Chưa chạy |
| WH-T06 | Chưa thực hiện | Chưa có | Chưa chạy |
| WH-T07 | Chưa thực hiện | Chưa có | Chưa chạy |
| WH-T08 | Chưa thực hiện | Chưa có | Chưa chạy |
| WH-T09 | Chưa thực hiện | Chưa có | Chưa chạy |
| WH-T10 | Chưa thực hiện | Chưa có | Chưa chạy |
| WH-T11 | Chưa thực hiện | Chưa có | Chưa chạy |
| WH-T12 | Chưa thực hiện | Chưa có | Chưa chạy |
| WH-T13 | Chưa thực hiện | Chưa có | Chưa chạy |

**Mẫu ghi một lần chạy:** timestamp + timezone; task/commit; command; exit code; test count; assertion về row/provider calls; nguồn fake/integration; log đã sanitize; giới hạn bằng chứng. Với deploy bổ sung release path, image digests, backup verification và trạng thái current/previous.

**Local-first26/11:** phần W-A local được giao rõ đã hoàn tất; không override WH-01/02 live/production gates hoặc đánh WH-T01/WH-03 DONE. Xem [WA-LOCAL-HANDOFF](WA-LOCAL-HANDOFF.md). Existing callback giữ compatibility parser; scoped normalizer chưa wired, không dùng prepared operation metadata làm live-vendor proof.

## WH-09 local checkpoint 28/11/2026

[Handoff](WH09-LOCAL-HANDOFF.md) / [verification](WH09-LOCAL-VERIFICATION.json): DONE_LOCAL_PARENT_PARTIAL. Durable ordered delivery, attempt fencing, safe retry and exact echo reconciliation verified locally. Accepted unique coverage 4231 passed / 0 unresolved failed / 13 skipped across six projects; all 87 WH09-related cases passed. Infrastructure uses a complete green rerun; API full run plus affected-class replay is reconciled by stable test name, not a single green full API/solution invocation. Release build 0 warnings/errors; scoped format, whitespace and 149-file migration checks passed. Owned runtime resources removed, 36 baseline DB names and four original containers preserved; external baseline evidence retained after automatic approval review rejected recursive deletion. Both gates remain off. Official WH09 TODO, W-C PARTIAL and 28 official tasks remain. Newer user authorization starts the four-role automatic remaining-batch loop after this checkpoint; prior stop-after-batch instructions remain historical. No deploy/provider activation.