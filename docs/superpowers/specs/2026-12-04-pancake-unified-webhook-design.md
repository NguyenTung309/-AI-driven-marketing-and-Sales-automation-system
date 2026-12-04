# Pancake Unified Webhook — Design

**Ngày:** 2026-12-04 · **Branch:** `feat/pancake-webhook` · **Trạng thái:** đã duyệt qua brainstorming, chờ review spec.

**Thay thế một phần SPEC-17** (`.sdd/specs/17-webhook-realtime-inbox/PLAN.md`): bỏ giả định HMAC + route `{tenantSlug}`, bỏ polling ngay trong thay đổi này. History sync / reconciliation / receipt table của SPEC-17 **không** nằm trong phạm vi.

## 1. Mục tiêu

Một URL webhook duy nhất cho mọi tài khoản Pancake. Admin Pancake chỉ dán URL này cho page đã tick webhook; ClawBot tự đọc `page_id` trong payload, phân tin về đúng tenant/inbox/hội thoại. Không cấu hình gì phía ClawBot ngoài việc page đã được kết nối thành Inbox (như hiện nay).

## 2. Sự thật từ tài liệu vendor (developer.pancake.biz/webhook)

- Mọi event: `POST` `application/json` tới cùng URL; endpoint phải trả HTTP `200`.
- Không có HMAC/signature. Nguồn gửi cố định IP `203.171.22.6`.
- Event: `messaging`, `conversation`, `post`, `subscription`, `connect_status`.
- Webhook bị tự tắt nếu trong 30 phút: error rate > 80% **và** ≥ 300 request lỗi (non-2xx, timeout, lỗi mạng).
- `request_id`/`timestamp` chỉ có ở `conversation` và `connect_status`. `subscription` không có `page_id`.
- Chưa rõ: request của nút "Verify and Save", timeout, retry. → nhận cả `GET` và `POST`, trả `200` nhanh.

## 3. Hiện trạng code (lý do phải sửa)

- `POST /webhooks/pancake/{tenantSlug}` bắt HMAC `x-pancake-signature` (Pancake không gửi) → luôn `401`; trả `202` thay vì `200`.
- nginx (`^/(api|auth|webhook|webhooks/meta)/`) và Gateway (route `/webhook/{**}` + `PancakeHmacMiddleware`) **không** định tuyến `/webhooks/pancake/*` tới API → route cũ chưa từng hoạt động thật.
- `PlatformFromPageId` coi `ttm_...` (TikTok) là `facebook`; ingestor lọc inbox theo platform → tin TikTok `ttm_` không tìm được inbox.
- Parser webhook bỏ tin chỉ có ảnh/file (đòi text) và thiếu `conversation_name`/`from_id`/`content_type` mà polling vẫn gửi.
- Rate limit API `webhook` 120/phút theo `RemoteIpAddress` = IP Gateway (dùng chung toàn hệ thống) → burst từ 22+ page sẽ bị `429`.
- `ChannelMessageIngestor` không có khóa/unique index chống tạo trùng hội thoại khi hai request cùng hội thoại chạy song song (polling cũ tuần tự qua consumer `ConcurrentMessageLimit = 1`).

## 4. Quyết định đã chốt

| # | Quyết định |
|---|---|
| D1 | Page lạ (không Inbox nào có `ExternalPageId` = `page_id`): trả `200`, không lưu, log warning có `page_id` + `event_type` (không log nội dung). |
| D2 | Một `page_id` có thể thuộc nhiều tenant: fan-out — ingest vào **mọi** Inbox active khớp, mỗi tenant độc lập. |
| D3 | Xác thực: token bí mật trên path (`/webhooks/pancake/{token}`, ≥ 32 ký tự, một token toàn hệ thống, so sánh constant-time) **và** allowlist IP (mặc định `203.171.22.6`; danh sách rỗng = tắt lớp IP). |
| D4 | Xử lý `messaging` + `connect_status`; `conversation`/`post`/`subscription` chỉ log rồi bỏ qua. |
| D5 | Tin nhắn qua RabbitMQ: handler publish `ChannelInboundMessageReceived` mỗi tenant (EF bus outbox có sẵn → RabbitMQ); `ChannelInboundMessageConsumer` có sẵn (worker) ghi DB + hẹn AI auto-reply. Không Hangfire. |
| D6 | Luôn trả `200` khi qua xác thực, kể cả lỗi nội bộ/JSON hỏng; sai token/IP → `404`. |
| D7 | Xóa route HMAC cũ, `PancakeHmacMiddleware`, cấu hình `WebhookSecret` của Gateway, script subscribe. Cột HMAC trong `pancake_configs` giữ trong DB, ngừng dùng. |
| D8 | Bỏ `PancakePollingService` (+ registration + tests). |
| D9 | `connect_status` lưu vào cột mới `inboxes.connection_status` / `connection_status_at`; chỉ ghi khi event mới hơn giá trị đang lưu; `ChannelHealthService` hiển thị. |

**Hệ quả của D5:** retry (`UseMessageRetry` 1s/5s/15s rồi error queue) và xử lý tuần tự (`ConcurrentMessageLimit = 1`, tránh tạo trùng Conversation) do consumer có sẵn đảm nhận — không cần retry job hay khóa riêng. Bus outbox: message được ghi vào SQL cùng `SaveChangesAsync` rồi relay; RabbitMQ chết không mất tin. Độ trễ thường dưới 1 giây, xấu nhất ~10 giây (`QueryDelay`). Comment được `CommentAutoReplyJob` (recurring scan có sẵn) trả lời, không còn enqueue ngay khi nhận.

## 5. Kiến trúc

```
Pancake ──POST──▶ nginx ──▶ Gateway (YARP, anonymous, X-Forwarded Append) ──▶ API
                                                                              │
  /webhooks/pancake/{token}  ── PancakeWebhookGuard (token + IP) ──404 nếu sai
                                                                              │
                              PancakeWebhookHandler.HandleAsync(rawBody) ─────┘
                                │ PancakeWebhookParser.ParseEnvelope
                                │ tìm Inbox theo page_id (IgnoreQueryFilters, mọi tenant)
                                ├─ messaging     → mỗi tenant: Publish(ChannelInboundMessageReceived)
                                ├─ connect_status → Inbox.ApplyConnectionStatus
                                ├─ khác / page lạ → log, bỏ qua
                                └─ SaveChangesAsync (ghi outbox + inbox)
                              ◀── 200
  outbox ──relay──▶ RabbitMQ ──▶ ChannelInboundMessageConsumer (có sẵn) ──▶ ingest DB + SignalR + hẹn AI auto-reply
```

### 5.1 Đơn vị và trách nhiệm

| Đơn vị | Vị trí | Trách nhiệm |
|---|---|---|
| `PancakeWebhookOptions` | `Infrastructure/Channels/Pancake/` | `Token`, `AllowedIps` (chuỗi phân cách dấu phẩy, mặc định `203.171.22.6`), `TrustedProxyCount` (mặc định `2`). Section `Pancake:Webhook`. |
| `PancakeWebhookGuard` | `Api/Endpoints/` | `IsAuthorized(token, HttpContext, options)`: token đủ dài + khớp constant-time; IP client thuộc allowlist. |
| `PancakeWebhookParser` | `Infrastructure/Channels/Pancake/` | Parse envelope (`event_type`, `page_id`, `timestamp`, `connect_status`, message); map message → `ChannelMessage` (text/attachment, comment/inbox theo `message.type`, `is_owner`, `conversation_name`, `from_id`, `content_type`). Chuyển từ `PancakeChannelAdapter.ParseMessagingWebhook`. |
| `PancakeWebhookHandler` | `Infrastructure/Channels/Pancake/` | Định tuyến theo `page_id`, fan-out publish RabbitMQ, `connect_status`. |
| `Inbox.ApplyConnectionStatus` | `Domain/Channels/Inbox.cs` | Ghi trạng thái nếu `at` mới hơn. |

### 5.2 Xác định IP client

nginx thêm IP thật vào `X-Forwarded-For`; Gateway thêm IP nginx (transform `X-Forwarded: Append` khai báo rõ trên route). Tại API: `TrustedProxyCount = N` → IP client = phần tử thứ `len − N` (0-based) của `X-Forwarded-For`; thiếu phần tử → từ chối. `N = 0` (chạy trực tiếp) → `Connection.RemoteIpAddress`. Không bật `ForwardedHeaders` toàn cục.

### 5.3 Rate limit

Endpoint Pancake `DisableRateLimiting()` (bỏ cả global limiter keyed theo IP Gateway). Bảo vệ bằng token + IP.

### 5.4 Platform

`ChannelMessage.Channel` lấy từ `Inbox.Platform` của inbox khớp (không đoán từ prefix) → ingestor luôn tìm đúng inbox, sửa lỗi `ttm_`. `PlatformFromPageId` vẫn bổ sung `ttm_` → `tiktok` cho đường `ParseAsync` của adapter.

## 6. Xử lý lỗi

| Tình huống | Kết quả |
|---|---|
| Token sai/thiếu cấu hình (< 32 ký tự), IP ngoài allowlist | `404`, log warning (không log token) |
| JSON hỏng / thiếu `event_type` | `200`, log warning |
| Page lạ | `200`, log warning `page_id` |
| Message không text và không attachment | bỏ qua |
| Ingest lỗi trong consumer | consumer retry 1s/5s/15s, hết lượt → error queue RabbitMQ (replay thủ công) |
| `SaveChangesAsync` (ghi outbox) lỗi — DB chết | endpoint log error, vẫn `200`; tin mất (không còn polling bù) |
| RabbitMQ chết | message nằm trong outbox, relay khi broker sống lại |
| Lỗi bất ngờ ngoài các nhánh trên (vd. DB chết khi tìm inbox) | endpoint bắt, log error, vẫn `200` |
| Tin trùng (Pancake gửi lại, consumer retry sau khi đã ingest) | ingestor chống trùng theo `external_message_id` |

## 7. Bảo mật & riêng tư

- Token chỉ ở env (`Pancake__Webhook__Token`); không log path chứa token.
- Không log nội dung tin, URL media.
- Nội dung tin nằm trong outbox/RabbitMQ (như luồng Meta hiện có); error queue cần nằm trong chính sách retention.
- Tenant authorization: tenant suy ra từ Inbox trong DB, không từ dữ liệu người gửi.

## 8. Kiểm thử

- Unit: guard (token/IP/proxy count), parser (5 event, attachment, comment, owner echo, `read_watermarks` lỏng, ví dụ docs mâu thuẫn `conversation.type`/`post`), domain `ApplyConnectionStatus`.
- Integration (`ApiTestFactory`, SQL thật, `IPublishEndpoint` giả): 404 sai token/IP; 200; publish một message cho **mỗi** tenant cùng page; page lạ không publish; `connect_status` cập nhật inbox; page `ttm_` publish với `Channel` = platform của inbox. Ingest DB thật kiểm ở smoke (consumer không chạy trong test passive).
- Chạy toàn bộ `dotnet test` sau khi xóa polling.
- Smoke thật: dán URL vào Pancake, bấm Verify and Save, nhắn thử 1 page Zalo + 1 page TikTok `ttm_` + 1 comment + 1 ảnh.

## 9. Ngoài phạm vi

History sync, reconciliation, bảng receipt, đồng bộ `conversation`/tags/assignee, `post`, `subscription`, nhiều API instance active.

## 10. Rủi ro còn lại

- Shape `attachments` trong webhook chưa có ví dụ thật (docs để `[]`); giả định giống API messages (`type`, `url`, `name`). Smoke test phải gửi ảnh để xác nhận.
- Mất polling: tin bị lỡ khi API down (Pancake không công bố retry) sẽ không được bù cho tới khi có reconciliation (SPEC-17).
- Nhóm Zalo im lặng không còn được backfill `is_group` (ingestor vẫn nhận diện qua `pzl_g_` khi có tin mới).
- Demo env-var page (`PANCAKE_PAGE_ID` không có Inbox) không còn nhận tin.
