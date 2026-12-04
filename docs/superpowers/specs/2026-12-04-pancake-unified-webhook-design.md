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
| D5 | Handler await `IBus.Publish(ChannelInboundMessageReceived)` trực tiếp tới RabbitMQ cho mỗi tenant, không SQL outbox. Worker hiện có ghi DB + hẹn AI auto-reply. Không Hangfire. |
| D6 | Luôn trả `200` khi qua xác thực, kể cả lỗi nội bộ/JSON hỏng; sai token/IP → `404`. |
| D7 | Xóa route HMAC cũ, `PancakeHmacMiddleware`, cấu hình `WebhookSecret` của Gateway, script subscribe. Cột HMAC trong `pancake_configs` giữ trong DB, ngừng dùng. |
| D8 | Chỉ bỏ `PancakePollingService` (+ registration + tests) sau khi gate media webhook ở §8.1 đạt: ảnh, video, audio, file nhận được qua webhook khi poller không chạy. |
| D9 | `connect_status` lưu vào cột mới `inboxes.connection_status` / `connection_status_at`; chỉ ghi khi event mới hơn giá trị đang lưu; `ChannelHealthService` hiển thị. |

**Hệ quả của D5:** consumer giữ retry 1s/5s/15s rồi error queue và `ConcurrentMessageLimit = 1`. Dùng `IBus`, không scoped `IPublishEndpoint` đang bị `UseBusOutbox` thay thế. Chờ broker xác nhận; ngân sách publish cho toàn bộ fan-out là 5 giây. Lỗi một tenant: log tenant/external message ID, tiếp tục tenant khác khi còn thời gian; vẫn 200 theo D6. Broker lỗi hoặc hết thời gian có thể mất tin; mất confirmation có thể gây giao trùng. Không có SQL outbox/relay cho luồng này; giữ outbox của các luồng khác. Comment tiếp tục do recurring `CommentAutoReplyJob` xử lý.

## 5. Kiến trúc

```
Pancake ──POST──▶ nginx ──▶ Gateway (YARP, anonymous, X-Forwarded Append) ──▶ API
                                                                              │
  /webhooks/pancake/{token}  ── PancakeWebhookGuard (token + IP) ──404 nếu sai
                                                                              │
                              PancakeWebhookHandler.HandleAsync(rawBody) ─────┘
                                │ PancakeWebhookParser.ParseEnvelope
                                │ tìm Inbox theo page_id (IgnoreQueryFilters, mọi tenant)
                                ├─ messaging     → mỗi tenant: await IBus.Publish trực tiếp RabbitMQ
                                ├─ connect_status → Inbox.ApplyConnectionStatus
                                ├─ khác / page lạ → log, bỏ qua
                                └─ SaveChangesAsync chỉ cho connect_status
                              ◀── 200
  RabbitMQ ──▶ ChannelInboundMessageConsumer (có sẵn) ──▶ ingest DB + SignalR + hẹn AI auto-reply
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

### 5.5 Điều kiện vận hành và giới hạn tiếp nhận

- Trước khi bật webhook, tạo queue/binding của consumer theo cấu hình MassTransit hiện có; queue durable, message persistent, publisher confirmation bật. Confirmation chỉ xác nhận broker nhận publish, không chứng minh có binding hay consumer đã xử lý. Test publish khi worker dừng rồi khởi động lại vẫn nhận tin, kể cả restart broker với volume giữ nguyên.
- Chỉ một instance consumer inbound active trong topology phase này nếu dựa vào `ConcurrentMessageLimit = 1`; giới hạn đó không phải khóa toàn hệ thống. Kiểm tra API/AgentService không vô tình tạo hai consumer active. Không tuyên bố thứ tự thời gian từ vendor: concurrent webhook có thể tới đảo thứ tự.
- Chỉ nginx được public; Gateway và API nằm trong mạng nội bộ tin cậy, không public port. Số proxy chỉ có ý nghĩa trong topology này; test gọi trực tiếp API/Gateway từ ngoài bị chặn.
- `AllowedIps` chỉ tắt khi chuỗi cấu hình rỗng/whitespace. Chuỗi không rỗng có phần tử IP sai hoặc `TrustedProxyCount < 0` phải fail validation; tuyệt đối không âm thầm tắt kiểm tra. Token sinh ngẫu nhiên mật mã, ít nhất 32 ký tự; redact path cả nginx/Gateway/API/tracing.
- Body tối đa 1 MiB, áp dụng cả request chunked trước khi đọc hết vào memory; quá giới hạn trả 413, là ngoại lệ của D6. Dùng giới hạn thời gian đọc/request của server; ngân sách publish 5 giây là giá trị ban đầu phải đo qua smoke Verify and Save, không phải timeout vendor đã xác nhận hoặc SLA toàn request.
- Chưa có connect_status thì hiển thị `unknown`; cấu hình token hợp lệ không đồng nghĩa webhook hoạt động. Hiển thị thời điểm trạng thái cuối cùng, không suy ra disconnected chỉ vì page ít tin. Event thiếu timestamp chỉ được đặt trạng thái đầu tiên nếu chưa có trạng thái; sau đó log và bỏ qua để không ghi đè bằng event không xác định thứ tự.

### 5.6 Bảo toàn hành vi UI, AI và media

- Parser giữ nguyên caption/text; URL media không thay thế nội dung. Đợt này giữ hợp đồng một attachment hiện có: lưu media đầu tiên vào `attachment_url`, `content_type`; nhiều attachment phải log số lượng bị bỏ qua (không log URL/nội dung). Hỗ trợ đầy đủ nhiều attachment để phase media của SPEC-17, không tuyên bố đã hỗ trợ.
- Chấp nhận text rỗng khi attachment hợp lệ có URL; URL phải là HTTPS hoặc HTTP hợp lệ, không render scheme thực thi. Unknown media có URL hiển thị link tải trung tính; không tự tải URL ở backend. Thiếu external message ID hoặc conversation ID: log lý do và bỏ qua, không tạo định danh ngẫu nhiên để vượt dedup.
- Notification sau commit phải mang AttachmentUrl; UI render caption và ảnh/video/audio/link file ngay khi có event. Media thiếu URL hiển thị unavailable, không làm mất caption. Khi SignalR reconnect, invalidate/refetch list, counts và hội thoại đang xem từ SQL; không gọi history API Pancake.
- Không đổi đường Sale gửi text hoặc thêm composer gửi media trong đợt này. Test text gửi thành công, owner echo tới trước/sau response không sinh thêm tin hay AI reply; Sale handover vẫn tạm ngừng AI.
- AI scheduling: trước khi thêm retry mới phải kiểm tra job/resumer hiện có. Dùng đường quét bù hiện có nếu đủ; test lỗi scheduling sau commit được bù mà không trả lời trùng. Nếu chưa có đường bù đạt yêu cầu, phải bổ sung tại consumer/resumer trước cutover; không đưa lại outbox.
- Giữ nguyên fan-out dữ liệu và policy AI từng tenant đã chốt. Cùng page thuộc nhiều tenant có thể phát nhiều AI reply: không tự chọn tenant hoặc thêm quyền gửi mới. Trước bật automation trên shared page phải có quyết định rõ của chủ hệ thống; smoke dùng page riêng mỗi tenant hoặc tắt AI của shared page. Đây là giới hạn vận hành, không phải cơ chế chống reply trùng đã có.
- Error queue phải có cảnh báo số lượng, hướng dẫn replay theo message ID/tenant và retention hiện có; replay không được tạo thêm message hoặc gửi lại phản hồi đã hoàn tất. Không tự purge error queue khi deploy.

### 5.7 Nơi lưu media: hiện tại và sau thay đổi này

- Code polling hiện tại lấy URL attachment từ Pancake. Ảnh/sticker dùng URL làm Text (sau ingest lưu vào Content/OriginalContent/RedactedContent theo quy tắc hiện có); video/audio/document dùng AttachmentUrl và tên/nhãn trong Content. Entity Message được persist vào bảng SQL `messages`; không có bước download binary hay upload object trong luồng Inbox.
- Frontend dùng URL trực tiếp trong img/video/audio hoặc link tải; máy người xem kết nối tới host media của nhà cung cấp. SQL giữ bản ghi tin và URL, không phải bản sao file. URL hết hạn/mất quyền/nguồn xóa thì bản ghi vẫn còn nhưng file có thể không mở được.
- Sau Task 7, media mới dùng AttachmentUrl cho tất cả loại, Content giữ caption; dữ liệu cũ vẫn đọc được bằng fallback. Không thay đổi nơi lưu binary.
- Repository có MinioDocumentStorage cho Docs/Content, được AgentService đăng ký khi có cấu hình `Docs:Storage:Minio:Endpoint`. Sự tồn tại của lớp/config này không chứng minh VPS đã dùng MinIO và không có nghĩa ảnh Inbox được lưu MinIO. Luồng Inbox hiện không gọi storage này.
- Tải bản sao media vào MinIO cần phạm vi riêng: storage key/metadata, quyền tenant, chặn SSRF/giới hạn tải, retry, retention và cấp lại URL truy cập. Không ghép vào thay đổi webhook hiện tại.

## 6. Xử lý lỗi

| Tình huống | Kết quả |
|---|---|
| Token sai/thiếu cấu hình (< 32 ký tự), IP ngoài allowlist | `404`, log warning (không log token) |
| JSON hỏng / thiếu `event_type` | `200`, log warning |
| Page lạ | `200`, log warning `page_id` |
| Message không text và không attachment | bỏ qua |
| Ingest lỗi trong consumer | consumer retry 1s/5s/15s, hết lượt → error queue RabbitMQ (replay thủ công) |
| DB lỗi khi resolve inbox/lưu connect_status | log error, vẫn `200`; tin/trạng thái có thể mất |
| RabbitMQ lỗi/timeout trước xác nhận | log tenant + external message ID, vẫn `200`; có nguy cơ mất tin, không có outbox để chuyển lại |
| Lỗi bất ngờ ngoài các nhánh trên (vd. DB chết khi tìm inbox) | endpoint bắt, log error, vẫn `200` |
| Tin trùng (Pancake gửi lại, consumer retry sau khi đã ingest) | ingestor chống trùng theo `external_message_id` |

## 7. Bảo mật & riêng tư

- Token chỉ ở env (`Pancake__Webhook__Token`); không log path chứa token.
- Không log nội dung tin, URL media.
- Nội dung tin nằm trong RabbitMQ; error queue cần nằm trong chính sách retention.
- Tenant authorization: tenant suy ra từ Inbox trong DB, không từ dữ liệu người gửi.

## 8. Kiểm thử

- Unit: guard (token/IP/proxy count), parser (5 event, attachment, comment, owner echo, `read_watermarks` lỏng, ví dụ docs mâu thuẫn `conversation.type`/`post`), domain `ApplyConnectionStatus`.
- Integration (`ApiTestFactory`, SQL thật, `IBus` giả): 404 sai token/IP; 200; publish mỗi tenant; page lạ không publish; connect_status lưu DB; platform từ Inbox. Test broker thật xác nhận publish trực tiếp và consumer lưu tin mà không cần SQL outbox/SaveChanges ở nhánh messaging. Test broker lỗi/timeout, fan-out lỗi một phần, log không lộ nội dung và vẫn 200.
- Chạy toàn bộ `dotnet test` sau khi xóa polling.
- Smoke thật: dán URL vào Pancake, bấm Verify and Save, thử text/comment và ma trận media §8.1 trên inbox test; ghi rõ capability từng kênh và kết quả thực tế.

### 8.1 Gate media bắt buộc trước bỏ polling

Test with poller disabled and webhook consumer active; never use polling to make this gate pass. Plan mapping: Task 2 parses, Task 7 persists/renders media, Task 8 restores missed UI notifications, Task 9 verifies AI/echo, Task 10 proves real-broker delivery. Task 11 removes polling only after these gates; Task 12 is final verification.

| Đầu vào khách gửi | Kết quả phải chứng minh |
|---|---|
| Ảnh không text | Một message lưu DB, content_type=photo, URL riêng, UI hiện ảnh ngay qua SignalR |
| Text + ảnh | Giữ nguyên caption, hiện caption cùng ảnh, không thay text bằng URL |
| Video không text | Một message + URL, UI có trình phát hoặc link mở/tải khi codec trình duyệt không hỗ trợ |
| Audio không text | Một message + URL, UI có trình phát hoặc link mở/tải khi codec không hỗ trợ |
| File không text | Một message + URL, UI có link tải; tên file có thì giữ, thiếu thì nhãn trung tính |
| Sticker | Hiển thị media từ AttachmentUrl, giữ fallback URL trong Content cho dữ liệu cũ |
| Giao lại cùng external ID | Chỉ một message, không thêm bubble hay AI reply |

- Chứng minh DB/realtime/reload/reconnect đều giữ media; DB lưu URL nhà cung cấp, không lưu binary hay đưa vào MinIO trong đợt này. URL hết hạn/lỗi phải hiện unavailable và fallback mở/tải; không im lặng ẩn cả tin hoặc mất caption.
- Payload fixture phải lấy từ callback thực tế rồi khử PII/token/URL nhạy cảm, xác minh shape attachments thay vì chỉ giả định giống polling API. Smoke page Zalo và TikTok `ttm_` với từng loại kênh thực sự hỗ trợ; loại vendor không hỗ trợ ghi rõ unsupported và bằng chứng, không đánh dấu pass giả. Media có trên API nhưng không có webhook tương ứng là blocker khi bỏ polling cho capability đó.
- Mỗi fixture hỗ trợ phải đi hết webhook → RabbitMQ thật → consumer → SQL → UI mà không poller. Với nhiều file, chỉ file đầu tiên được giữ theo giới hạn §5.6 và phải ghi rõ số bị bỏ qua; gate này không mở rộng sang multi-attachment hoặc chức năng Sale upload/gửi media.

## 9. Ngoài phạm vi

History sync, reconciliation, bảng receipt, đồng bộ `conversation`/tags/assignee, `post`, `subscription`, nhiều API instance active.

## 10. Rủi ro còn lại

- Shape `attachments` trong webhook chưa có ví dụ thật (docs để `[]`); chỉ được bỏ poller sau khi thu fixture và xác nhận từng loại media theo §8.1.
- Mất polling: tin bị lỡ khi API down (Pancake không công bố retry) sẽ không được bù cho tới khi có reconciliation (SPEC-17).
- Nhóm Zalo im lặng không còn được backfill `is_group` (ingestor vẫn nhận diện qua `pzl_g_` khi có tin mới).
- Demo env-var page (`PANCAKE_PAGE_ID` không có Inbox) không còn nhận tin.
