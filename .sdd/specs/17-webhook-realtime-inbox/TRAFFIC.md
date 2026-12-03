# Webhook, HTTP gửi tin và SignalR — thiết kế tải cho 10 Sale

**Ngày:** 2026-11-05. **Status:** `DESIGN ACCEPTED / NOT IMPLEMENTED`. Người dùng chốt **một API active, SignalR + Redis bridge hiện có, không dùng Redis Backplane/Redis Streams** theo [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md); khoảng **10 Sale mở Inbox cùng lúc**. Số đo bên dưới là snapshot; profile kiểm thử tải chưa chạy.

## 1. Luồng đã chốt

```mermaid
flowchart TD
    Z[Khách dùng Zalo / mạng xã hội] --> P[Pancake]
    P -->|HTTPS webhook| A[Gateway + durable accept]
    A -->|SQL receipt + outbox, ACK nhanh| Q[RabbitMQ]
    Q --> I[Lưu Inbox message]
    I --> L[Queue Lead: tự chấm tin mới]
    I --> C[Queue Chat: chỉ reply khi bật]
    I --> N[Queue notification: IInboxNotifier theo host]
    N -->|Tại API| HUB[SignalR tại một API active]
    N -->|Tại AgentService| RED[Redis Pub/Sub bridge]
    RED --> RELAY[RedisInboxEventRelay tại API]
    RELAY --> HUB
    HUB -->|WebSocket khi hỗ trợ| U[Trình duyệt Sale được cấp quyền]
    U -->|HTTP POST + clientMessageId| S[SQL pending send + outbox]
    S --> O[Outbound worker có quota]
    O -->|Pancake Send API| P
```

- **Pancake → backend:** webhook HTTP, không mở WebSocket cho từng khách Zalo trên VPS này. Khách kết nối với Zalo/Pancake ở hệ thống của họ.
- **Backend → trình duyệt:** tận dụng SignalR hiện có; mỗi tab đang mở Inbox dùng một kết nối Inbox, không tạo một kết nối cho mỗi hội thoại. Các hub khác có thể có connection riêng;20 tab không đồng nghĩa tổng cả server chỉ có20 TCP sockets.
- **Sale → backend:** HTTP POST vẫn phù hợp cho gửi tin có auth/idempotency/202/delivery state. Chat hai chiều không bắt buộc mọi hướng đều dùng WebSocket. File upload/download qua HTTP/object storage; SignalR chỉ gửi event/metadata, không stream file bytes.
- **Sự thật dữ liệu:** SQL; SignalR/Redis chỉ thông báo. Mất push phải tải bù qua API/cursor, không xem WebSocket là durable queue.
- **Worker → API:** consumer notification gọi `IInboxNotifier` theo host; API gửi trực tiếp, AgentService đi qua Redis bridge. Mỗi delivery chọn một đường; relay chỉ đẩy Hub, không phát lại bus/bridge. Queue Lead/Chat/notifier độc lập; SQL intent/outbox nằm cùng transaction lưu message theo PLAN. Redis cache/bridge được giữ; không thêm backplane hoặc Streams.

Người dùng đã chọn **webhook + HTTP send + SignalR/Redis bridge + RabbitMQ/MassTransit**, một API active. Polling10s gây chờ và API calls ngay cả khi rảnh; raw WebSocket tự viết phải làm lại auth/reconnect/routing mà chưa có lợi ích được chứng minh ở quy mô10 Sale.

## 2. Source đã có, phần còn thiếu

Đối chiếu code ngày lập tài liệu:

- API `Program.cs` dùng `AddSignalR()` và map `/hubs/inbox`.
- Frontend `useInboxRealtime.ts` dùng `@microsoft/signalr`, có automatic reconnect, nhưng `onreconnected` hiện chỉ đổi trạng thái; chưa chứng minh refetch gap đầy đủ.
- `SignalRInboxNotifier` gửi theo nhóm admin/inbox/assigned user; cần bảo vệ membership chặt, đặc biệt case user không có inbox trong `InboxHub`.
- `RedisBridgeInboxNotifier` + `RedisInboxEventRelay` là bridge tự viết từ AgentService sang API. Đây **không phải** bằng chứng cấu hình chuẩn `AddStackExchangeRedis` đã có.
- Mỗi message thường invalidate conversation detail; dưới burst phải coalesce list/count/detail refresh và dùng cursor/thông tin event, tránh một push nhân thành nhiều query tải cả lịch sử.

WH-07 kiểm đường notifier theo host; WH-11 xử lý reconnect/scope/query coalescing; WH-20 đo tải một API. Topology nhiều API active nằm ngoài phase, cần quyết định riêng trước khi nhân container.

## 3. Quan sát production chỉ đọc

### 3.1. SQL và tài nguyên, khoảng 16:13–16:15 giờ Việt Nam

| Chỉ số | Kết quả quan sát |
|---|---:|
| Tổng message đã lưu, tenant default | 11.837 |
| Inbound contact đã lưu toàn bộ | 3.439 |
| Inbound contact có provider SentAt trong24h | 1.426 |
| Trong đó tin thuộc hội thoại nhóm | 207 |
| Hội thoại/inbox có tin trong24h | 318 / 9 |
| Phút có nhiều inbound đã lưu nhất24h | 58 tin/phút, 13:51 giờ Việt Nam |
| Inbound đã lưu có SentAt trong giờ gần nhất | 0 |
| Max SentAt của mọi message đã lưu | 15:07:13 giờ Việt Nam |
| VPS nproc / tổng RAM | 24 vCPU báo bởi OS / khoảng23,46GiB |
| RAM available tại snapshot | khoảng17,53GiB |
| API / AgentService / SQL memory snapshot | khoảng705,5MiB / 506,4MiB / 2,76GiB |
| API CPU tại một snapshot Docker | 16,35% theo cách báo Docker; không phải tổng CPU host |
| Health readiness gateway | HTTP500 |

SQL thống kê theo `messages.sent_at` do provider cung cấp, **không phải** first-ingested timestamp. Nó có thể gồm đồng bộ lịch sử, edit/echo tùy schema/ingestion; không dùng1.426/24h làm rate live chắc chắn. Số liệu đã lưu còn thiếu khi ingestion đang tắc.

### 3.2. Sample queue trong khoảng60,43 giây

| UTC (giờ VN = UTC+7) | Ready | Unacked | Publish counter | ACK counter | SQL tổng messages |
|---|---:|---:|---:|---:|---:|
| 09:14:47.910 | 1.397 | 2 | 13.060 | 11.661 | 11.837 |
| 09:15:08.065 | 1.398 | 2 | 13.061 | 11.661 | 11.837 |
| 09:15:28.203 | 1.410 | 2 | 13.074 | 11.661 | 11.837 |
| 09:15:48.342 | 1.413 | 2 | 13.076 | 11.661 | 11.837 |

Queue `ChannelInboundMessage`:2 consumers, state running. Trong mẫu, **16 envelope mới publish**, xấp xỉ15,9 envelope/phút; ACK và SQL message count không tăng. `OutboxMessage` pending0, SQL active-request snapshot không có query đang chờ. Đây là bằng chứng hàng đợi nhận tin đang bị nghẽn/không tiến triển trong mẫu, chưa phải root cause.

Envelope queue có thể là owner echo, group, history hoặc delivery trùng; không gọi16 envelope là16 khách/tin private duy nhất. Mẫu một phút không bao quát cả ngày hoặc giờ cao điểm; chưa có counter chính xác số WebSocket Sale đang mở.

**Kết luận giới hạn:** snapshot không cho thấy RAM host đã cạn; không đủ kết luận hệ thống không thể quá tải. Việc queue có2 consumer nhưng0 ACK cần chẩn đoán trước khi dùng DB throughput để sizing hoặc cam kết webhook sẽ nhanh. Không restart, purge queue, thay concurrency hay gửi tin khách trong lần đo này.

### 3.3. Dependency probe,16:19 giờ Việt Nam

- Qdrant `/healthz` và `/collections/contacts_v384` đều timeout sau khoảng5giây ở mỗi request đọc.
- Trong đoạn log Qdrant5phút được đọc, có960 lần chuỗi `Too many open files`. Đây là số lần xuất hiện chuỗi, không khẳng định960 request độc lập.
- Source `ChannelMessageIngestor.UpsertContactAsync` đang await contact embedding trước bước lưu message; `ContactEmbeddingSync` await vector upsert. Vì vậy dependency vector lỗi/chậm là hướng chẩn đoán phù hợp cho ingress bị giữ; chưa có stack dump của hai consumer để chứng minh nguyên nhân duy nhất.
- API log cũng có timeout của readiness check và lỗi SMTP; không gộp mọi lỗi này thành cùng một nguyên nhân queue tắc. Chưa thay limit/file descriptor, restart container hoặc sửa code trong lần quan sát.

### 3.4. Snapshot số API instance,17:35 giờ Việt Nam

Kiểm tra chỉ đọc lúc `2026-11-05T10:35:12Z`: Docker có **một API** `clawbot-production-api-1`, một AgentService, một Gateway và một Web. Ba ứng dụng sau không được tính là API replica. API/Gateway/Qdrant báo `unhealthy` trong snapshot; chưa sửa hoặc restart. Đây là cơ sở topology cho quyết định, không phải bằng chứng hệ thống healthy hoặc sức chịu tải.

Bản số liệu tổng hợp không chứa text khách/credential: [PRODUCTION-TRAFFIC.json](PRODUCTION-TRAFFIC.json).

## 4. Khi nào kết nối mở gây tải?

WebSocket dùng socket/RAM/heartbeat khi idle. Chi phí giao dữ liệu còn phụ thuộc:

```text
Fan-out events/giây ≈ events vào/giây × số tab được phép nhận mỗi event
Bandwidth payload ≈ fan-out events/giây × bytes/event
Backlog tăng/giây ≈ publish/giây − hoàn tất/giây
Drain time ≈ backlog / (throughput xử lý − traffic mới), chỉ khi mẫu số dương
```

Ví dụ minh họa, không phải benchmark VPS:2event/s ×2tab liên quan ×2KB ≈8KB/s payload, chưa tính TLS/frame/HTTP refetch. Broadcast2event/s tới20tab là80KB/s. Cùng10 Sale nhưng nhận nhiều event cho mọi page và refetch timeline dài có thể gây nhiều SQL hơn bản thân kết nối idle.

Queue hấp thụ burst hữu hạn, không tăng công suất xử lý: nếu consumer0 ACK như mẫu hiện tại thì backlog không drain; thêm webhook chỉ thay cách tin vào. Worker độc lập cùng process/VPS vẫn dùng chung CPU/RAM/DB.

Microsoft xác nhận persistent connections dùng socket/RAM; nhiều instance cần cơ chế phân phối event và thường có session affinity. Phase này chốt một API active, không cần Redis Backplane để phân phối giữa API: [SignalR scaling ASP.NET Core8](https://learn.microsoft.com/en-us/aspnet/core/signalr/scale?view=aspnetcore-8.0).

## 5. Biện pháp theo từng đoạn

| Đoạn | Biện pháp phase này | Chỉ số/gate |
|---|---|---|
| HTTP webhook | Validate + durable receipt/outbox rồi ACK; không chờ AI/embedding; body limit; per-tenant fairness | ACK p95 mục tiêu<1s; lỗi/auto-disable; DB commit latency |
| Inbox ingest | Message+event atomic; dedup đúng scope; kiểm dependency embedding để lỗi vector không treo luồng bền vững | publish/ACK/commit rate, pending oldest, retry/error |
| Queue workers | Endpoint/concurrency/prefetch có giới hạn; Lead/Chat/notifier/outbound tách; phân vùng hội thoại khi cần | backlog/drain rate, consumer duration, classifier timeout/429 |
| Sale send | client key + pending state + safe claim; quota theo page; outbound quan trọng hơn history | queue delay, unknown-send, per-page429 |
| Realtime | Một API/SignalR + Redis bridge theo host; push nhỏ theo quyền inbox; một Inbox connection/tab; debounce refresh/typing; reconnect backoff+jitter; không gửi raw files | active connections, payload/fan-out, UI delay, API requests/event |
| Database | Index/cursor, query bounded, không load cả lịch sử; batch hợp lý | query p95/CPU/IO/locks/connection pool |
| History/reconcile/media | Low priority, pagination/checkpoint, quota riêng không vượt cap vendor; stream giới hạn |429/backoff, watermark lag, disk/network |

Khi SQL không thể lưu receipt, trả lỗi có quan sát, không trả200 giả rồi làm mất tin. Provider retry cụ thể chưa được xác minh; queue capacity/storage phải có cảnh báo trước đầy, recovery qua reconciliation theo checkpoint khi provider bỏ event. Không dùng Redis pub/sub làm backlog bền vững.

## 6. Load test đề xuất, chưa chạy

Với10 Sale, bắt đầu **20 tab Inbox giả lập trên một API active với SignalR/Redis bridge, không backplane/Streams**, mỗi Sale hai tab, user/inbox permissions có dữ liệu tách biệt. Đây là profile test dự phòng, không phải khẳng định có20 tab thật trên production.

| Profile | Synthetic input | Mục tiêu |
|---|---|---|
| Steady | 5 message/s trong15phút,20tab | Khoảng5 lần đỉnh58/phút đã lưu; không mất/trùng, pending không tăng vô hạn |
| Burst | 20 message/s trong60giây rồi về steady | Đo queue tăng và drain thật, giữ thứ tự từng hội thoại |
| Reconnect | Ngắt/kết nối lại20tab rải/jitter, có tin trong gap | Refetch đúng dữ liệu/quyền; không HTTP storm |
| Slow dependency | Classifier fake chậm/rate429, Redis bridge/broker ngắt ngắn | Ingress vẫn durable; SQL/Lead tiến triển khi chỉ push lỗi, UI tải bù khi kết nối phục hồi |
| Media/history | Có media và sync low priority trong traffic live | Không để tải file/history chiếm hết quota/socket/SQL |

Các bài dùng DB/queue/provider fake cô lập và dữ liệu synthetic; không stress traffic lên khách thật/Pancake production. LLM thật chỉ smoke nhỏ có kiểm soát; không giả throughput LLM thật bằng một stub trả tức thì. Ghi p50/p95/p99, lỗi, socket/RAM/CPU/IO/SQL, queue tuổi lớn nhất và drain time. Chỉ tăng giới hạn worker sau khi có số đo và per-page quota vẫn đúng.

Mục tiêu kế thừa SPEC-17: ACK p95<1s, committed-message→UI p95<2s trong tải được chọn; Lead p95<60s theo SPEC-19. Không coi là SLA Zalo→Sale end-to-end khi provider trễ/backpressure.

## 7. Lộ trình tăng tài nguyên

1. Với10 Sale, tận dụng một API instance/SignalR hiện có và sửa bottleneck được chứng minh; chưa có lý do dựng raw WebSocket service mới hoặc cluster.
2. Nếu LLM/worker làm API chậm, giới hạn concurrency/timeout và tách process/host khi số đo cần; tách queue không tự tách tài nguyên vật lý.
3. Khi CPU/SQL/socket hoặc queue drain không đạt gate dưới traffic thật, tăng tài nguyên hoặc thêm worker theo partition hội thoại; không tăng parallelism làm đảo thứ tự/gửi đôi.
4. Nếu cần nhiều API active, tạo quyết định kiến trúc riêng về routing/fan-out, quyền và reconnect trước scale-out. Phase hiện tại không triển khai hoặc tự bật Redis Backplane/Streams. API candidate passive không nhận user traffic/hub hoặc cùng tham gia notifier.

Backplane không tăng dung lượng SQL/LLM và không replay event đã mất khi Redis lỗi; client vẫn tải bù SQL. Nguồn: [Microsoft Redis backplane](https://learn.microsoft.com/en-us/aspnet/core/signalr/redis-backplane?view=aspnetcore-8.0).

**Quy ước đã cập nhật:** [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md), được người dùng chốt ngày 2026-11-05, thay yêu cầu Redis Backplane vô điều kiện trước staging của ADR-004 và làm rõ Redis trong Constitution. WH-11/WH-21 kiểm một API active + SignalR/Redis bridge, quyền và tải bù, thay cho gate cài backplane. Một API chưa có HA; rollout phải giữ health/backup/rollback gates.

## 8. Gate provider và policy cần review

Theo [RESEARCH](RESEARCH.md), chưa có bằng chứng live về auth/header webhook và support chính xác cho các page `pzl_`. WH-01 đóng gate trước gỡ poller. Hệ thống hiện bắt HMAC không đồng nghĩa vendor thực sự ký đúng cách đó; không tắt kiểm tra để ép chạy.

SPEC-19 hiện không score history/reconciliation. Tin mới sau activation nhưng chỉ được reconciliation cứu về cũng đang bị loại theo source policy hiện tại; nếu muốn score trường hợp đó cần quyết định riêng dùng cutoff + MessageId, không bật chấm lịch sử tổng thể. Tài liệu brainstorm chưa thay policy.

Quan sát production lần này là snapshot + khoảng một phút sample, không phải monitoring liên tục. Cần đo thêm khi ingress đã phục hồi và trong giờ cao điểm trước sizing/rollout; chưa chạy benchmark hoặc chẩn đoán xong root cause queue tắc.
