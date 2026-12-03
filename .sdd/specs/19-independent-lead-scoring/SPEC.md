# SPEC-19 — Chấm Lead độc lập với Chat Agent

**Ngày:** 2026-11-05. **Trạng thái:** `PLANNED / NOT IMPLEMENTED`.

Phạm vi sản phẩm được người dùng chốt trong hội thoại; tài liệu này chưa phải bằng chứng worker đã chạy. [PLAN](PLAN.md) dành cho lần implement sau. [EVIDENCE](EVIDENCE.md) ghi riêng việc provision 8 trọng số trên production.

## 1. Mục tiêu và quyết định đã chốt

Tự động chấm Lead khi lưu tin khách mới, kể cả khi tắt `chat-agent` hoặc nút “AI đang chat” của hội thoại. Giữ cách chấm hiện tại và quyền Sale theo page/inbox đang phụ trách.

| Nội dung | Quyết định |
|---|---|
| Hàng đợi | RabbitMQ + MassTransit đã có; không thêm broker hoặc service triển khai riêng. |
| Realtime dùng chung | Một API active + SignalR/Redis Pub/Sub bridge hiện có; không Redis Backplane/Redis Streams theo [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md). Không thay scoring hoặc toggle bằng đường thông báo. |
| Tín hiệu, trọng số, cộng điểm, stage | Tái sử dụng classifier, `LeadScoringEngine`, `LeadAutoScorer` và Domain hiện có. |
| Trigger | Tin khách mới đã persist; không chờ Chat reply, debounce hoặc Chat gRPC thành công. |
| Phạm vi dữ liệu | Chỉ tin mới kể từ mốc bật worker; không quét/chấm lại lịch sử hoặc reset điểm cũ. |
| Chấm lại | Không có tính năng chấm lại; gỡ đường recompute lịch sử ở API/orchestrator. Redelivery kỹ thuật của cùng tin chưa hoàn tất không phải chấm lại. |
| Sale | Giữ membership inbox và quyền hiện tại; không tự chuyển lead Nóng sang Sale khác trong tenant. |
| Triển khai hiện tại | Chỉ tài liệu + provision 8 trọng số đã được yêu cầu; chưa sửa/deploy worker. |

Yêu cầu cuối cùng “giữ đúng quy tắc hiện tại, chỉ tách worker” là phạm vi chuẩn. Không áp dụng đề xuất cửa sổ 30 ngày, mỗi tín hiệu chỉ cộng một lần trong 30 ngày, giới hạn điểm 100 hoặc bộ lọc tạo lead mới chặt hơn. “Có tín hiệu quan tâm” trong thiết kế này dùng đúng bộ tín hiệu hiện hữu; không thêm điều kiện bắt buộc một trong bảy mã `asked_*`/`purchase_intent` để loại `fast_reply` khỏi khả năng tạo lead hiện tại.

## 2. Quy tắc phải giữ

Nguồn: `src/shared/Clawbot.Domain/Leads/LeadScoringDefaults.cs` và `src/agents/Clawbot.AgentService/Services/LeadAutoScorer.cs`.

| Event code | Nội dung | Điểm |
|---|---|---:|
| `asked_substantive_question` | Câu hỏi thực chất | 8 |
| `asked_class_size` | Hỏi sĩ số lớp | 12 |
| `asked_schedule` | Hỏi lịch học | 10 |
| `asked_teacher` | Hỏi giáo viên | 10 |
| `asked_commitment` | Hỏi cam kết đầu ra | 15 |
| `asked_price` | Hỏi học phí/giá | 9 |
| `purchase_intent` | Muốn đăng ký/thanh toán | 20 |
| `fast_reply` | Trả lời trong tối đa 5 phút sau tin outbound gần nhất trước đó | 5 |

- Trọng số đọc từ `lead_scoring_rules` active của đúng tenant. Giữ exact-code/legacy-alias và ưu tiên rule riêng platform so với generic. Provision không thêm mã thứ chín `sends_dm`.
- Classifier hiện có nhận diện nhiều tín hiệu; giữ keyword fallback và việc kiểm tra allowed codes. LLM không quyết định trọng số.
- Trong một tin, mỗi event code tính một lần. Các tin mới khác nhau có thể tiếp tục cộng cùng tín hiệu theo guard hiện có; không dedup theo nội dung hay theo tháng.
- `fast_reply` so với outbound trước tin khách, gồm tin Sale hoặc AI, không đòi Chat Agent vừa tạo reply. Chính `fast_reply` hiện có thể làm tập tín hiệu khác rỗng và tạo lead; giữ hành vi này.
- Không có tín hiệu: không tạo lead; lead đã có vẫn được `TouchInboundActivity` theo Domain.
- Điểm cộng dồn: `max(0, previous + delta)`, không cap 100. `cold < 30`, `warm 30..69`, `hot >= 70`.
- Giữ `customer`/`lost`, reactivation, audit `score_adjust`/`stage_change` và guard timestamp hiện có. Tin có `MessageAt <= LastActivityAt` hiện không cộng điểm; không âm thầm sửa quy tắc này trong phase tách worker. Receipt MessageId bổ sung chống giao trùng, không thay guard timestamp bằng thuật toán khác.
- Bỏ hội thoại nhóm, thiếu contact hoặc text trống như đường chấm hiện tại. Scoring mới chỉ nhận tin khách riêng tư (`in`, `contact`, text/DM), không lấy outbound/owner echo/comment để khởi động chấm private lead.
- Một lead hiện được resolve theo tenant + contact, không phải mỗi tin tạo một lead. Không tự merge contact theo tên/điện thoại hoặc chuyển sang mô hình lead-per-page trong phase này.

## 3. Hiện trạng và seam cần thay

| Vị trí | Hiện trạng | Thay đổi cần thiết |
|---|---|---|
| `ChatAgentGrpcService.TryAutoScoreLeadAsync` | Gọi scorer sau pipeline trả lời Chat; lỗi Chat/tắt Chat có thể làm không chấm | Gỡ dependency và điểm gọi này khi consumer mới thay thế. |
| `LeadAutoScorer` | LLM scope đang dùng `chat-agent` | Chuyển thành `lead-agent`, giữ thuật toán nghiệp vụ. |
| `ChannelMessageIngestor` | Lưu message rồi notifier; chưa có event commit dùng chung | Ghi intent Lead và event bằng cùng DbContext/transaction với message, trước notifier. |
| `ChannelInboundMessageConsumer` | Ingest rồi debounce Chat; shared DI chạy ở API hoặc AgentService | Giữ Chat debounce/guards; không đặt scorer bên trong nhánh Chat. |
| `DomainEventDispatchInterceptor` | Tạo scope mới cho từng publisher | Không coi comment “same transaction” là bằng chứng; sửa scope có kiểm thử SQL/RabbitMQ trước rollout. |
| `LeadBatchRescorer` | Recompute từ lịch sử; seed thêm `sends_dm` | Tách helper provision tám rule, retire đường recompute theo mục 8. |
| `LeadScopeResolver` | Sale thấy lead owner của mình **hoặc** contact có hội thoại trong inbox membership | Giữ query/quyền; bảo vệ owner tự động để không mở quyền Sale ngoài page. |

Module worker có interface nhận **TenantId + MessageId**. Text, platform, contact, inbox và owner luôn tải từ SQL; không nhận dữ liệu phân quyền từ payload bên ngoài.

## 4. Luồng đích

```mermaid
flowchart TD
    I[Nhận tin Pancake] --> P[SQL: message + intent Lead + outbox]
    P --> C[Chat debounce hiện có]
    C --> G{Chat và AI hội thoại bật?}
    G -->|Có| R[Chat reply]
    G -->|Không| N[Không Chat reply]
    P --> B[RabbitMQ: InboxMessageCommitted]
    B --> L[Queue Lead riêng / AgentService]
    L --> S[Scorer hiện có dưới lead-agent]
    S --> D[SQL: điểm + audit + receipt + lifecycle outbox]
```

Chat và Lead độc lập về công việc, retry và toggle; vẫn dùng cùng process AgentService, SQL và broker. Không cam kết cách ly sự cố toàn VPS hoặc toàn process. Không cần hoàn tất migration webhook SPEC-17 để làm phase này.

### 4.1. Event và đăng ký

Tái sử dụng hợp đồng đã thiết kế trong [SPEC-17/PLAN](../17-webhook-realtime-inbox/PLAN.md):

```csharp
public sealed record InboxMessageCommitted(Guid TenantId, Guid MessageId);
```

- SharedKernel giữ contract duy nhất. Một message persist mới phát một logical event; dedup ingest không tạo intent khác.
- Receive endpoint `lead-message-scoring` chỉ đăng ký ở AgentService, không ở API. API và AgentService vẫn có thể consume raw ingest như hiện tại.
- Lead không được consume cạnh tranh cùng queue raw ingest với Chat. Subscriber notifier của SPEC-17 dùng queue riêng khi phase đó triển khai; tên contract không tạo quyền ACK thay subscriber khác.
- Giữ scoped publisher ở đúng DbContext lưu message. Nếu chạy trong MassTransit consume scope, phải cấu hình EF consumer outbox tương ứng để publish không thoát khỏi SQL transaction.
- Giữ scope Domain event cho lifecycle events của Lead; kiểm chứng commit/rollback/broker outage. Transport at-least-once, business write idempotent; không tuyên bố exactly-once RabbitMQ.
- Nhánh Lead không gọi Chat gRPC, không đọc Chat status/AI hội thoại để quyết định chấm, không dùng Qdrant/RAG để tính điểm.

### 4.2. Mốc bật và nguồn tin

Mốc một lần theo tenant trong SQL: `lead_scoring_activation.enabled_at`. Khởi tạo NULL/off khi migrate; set bằng giờ SQL UTC lúc cutover đã dừng ingest ngắn để drain queue cũ. Không tự đổi mốc khi restart.

Raw event mở rộng optional ở cuối để đọc queue cũ:

```csharp
public sealed record ChannelInboundMessageReceived(
    Guid TenantId, ChannelMessage Message,
    string Source = "legacy", DateTimeOffset? AcceptedAt = null);
```

`AcceptedAt` do producer nội bộ đặt khi nhận tin lần đầu, không lấy từ payload nhà cung cấp và không cập nhật khi retry. Poller live mới dùng `Source="live-poll"`; webhook/history/reconciliation theo SPEC-17. Producer cũ không có timestamp vẫn ingest Inbox nhưng không đủ điều kiện chấm Lead mới.

Điều kiện tạo intent: activation đã bật; `AcceptedAt >= enabled_at`; private inbound mới, có text/contact; source là live (`live-poll` hoặc `webhook`); `SentAt >= enabled_at`. Ràng buộc cuối chặn tin lịch sử mới tải được sau cutover; timestamp bất thường có metric để vận hành kiểm tra, không tự kéo lịch sử vào scope. History/reconciliation/legacy không tạo intent chấm. Tin hiện hữu trong DB không được seed intent.

Đổi Source trong SPEC-17 là bổ sung tương thích, không bật `automation_eligible` Chat cho dữ liệu history/reconciliation. Lỗi notifier sau khi SQL commit không làm mất intent Lead.

### 4.3. Receipt và transaction xử lý

`lead_message_evaluations` có khóa `(tenant_id, message_id)`, metadata `source`, `accepted_at`, `received_at`, `state`, `lead_id`, `delta`, `reason_code`, `processed_at`; không lưu thêm raw text. Ingest tạo `pending` cùng message/outbox. Consumer chỉ xử lý intent đã tồn tại; event giả/sai tenant không tự tạo intent.

1. Tải message + conversation + intent cùng tenant; kiểm tra điều kiện lại. Terminal receipt trả về không cộng điểm.
2. Classify ngoài transaction khóa SQL dài; dùng LLM scope `lead-agent`. Keyword fallback giữ như hiện tại.
3. Transaction ngắn serialize tenant+contact, reload intent/lead/rules, chạy cùng guard timestamp và cách áp dụng điểm hiện tại. Ghi `applied` hoặc `skipped` (`no_signal`, `stale_message`, `ineligible`) với lý do.
4. Điểm, activity, terminal receipt và lifecycle outbox commit cùng transaction. Lỗi trước commit không được ghi completed hoặc ACK thành công.
5. Concurrent same-contact giữa các worker serialize bằng SQL transaction application lock; unique receipt chặn duplicate MessageId, retry toàn transaction có giới hạn. Giữ cách resolve lead hiện tại; không áp unique contact toàn CRM làm hỏng import/manual-create hoặc merge duplicate lead cũ. Race với luồng tạo lead thủ công ngoài worker là giới hạn hiện hữu cần ghi trong evidence, không mở rộng thành redesign CRM.

Worker retry transient sau 1/5/15 giây rồi chuyển `_error` và cảnh báo. Crash sau commit trước ACK redeliver không cộng lần hai. `lead-agent` riêng bị dừng/từ chối budget: không chấm, không đánh terminal thành công; lưu công việc trong retry/error queue để vận hành replay. Không thêm UI chấm lại hoặc tự quét lịch sử để thay cho replay. `StartupMode=passive` không consume.

## 5. Sale, owner và quyền truy cập

- Giữ `LeadScopeResolver`, permission Admin/SalesLead và `inbox_members`; không đổi API sang query mọi lead trong tenant cho Sale.
- Lead mới từ page: ưu tiên `conversation.AssignedTo` nếu là Sale hợp lệ có membership inbox; nếu không có, dùng Sale duy nhất của inbox. Nếu nhiều/không có Sale hợp lệ: để owner trống, không chọn người ít bận ngoài page; quyền membership hiện tại vẫn áp dụng.
- Lead đã có không đổi owner khi tăng điểm hoặc trở thành Nóng. `LeadBecameHotConsumer` không fallback chọn Sale toàn tenant cho lead phát sinh từ inbox. Không phát notification chứa dữ liệu lead tới Sale ngoài scope khi owner chưa resolve.
- Giữ thao tác giao lead thủ công của người có quyền; worker không thêm tính năng điều phối mới.
- Hiện một contact có thể có hội thoại ở nhiều inbox, và scope dùng điều kiện OR owner/membership. Vì vậy code hiện tại không phải chứng minh tuyệt đối “một contact chỉ hiện ở một page”. Preflight phải tìm contact/lead/owner chia sẻ nhiều inbox. Nếu gặp trường hợp gây lộ chéo Sale, dừng rollout phần đó để quyết định riêng; không tự đổi identity hoặc backfill/reassign dữ liệu cũ trong phase tách worker.

## 6. Lifecycle và tác động gửi tin

Giữ Domain events và consumer lifecycle hiện có để không đổi tính chất stage/audit. Không thêm, kích hoạt hoặc sửa nội dung drip, schedule hay follow-up trong phase này. Worker chấm Lead không gửi tin khách hoặc bật lại Chat.

`LeadBecameWarmConsumer` hiện có thể enroll drip và `LeadBecameHotConsumer` đánh thức schedule. Tách worker làm các event này có thể phát dù Chat tắt; đây là rủi ro tích hợp phải kiểm tra cấu hình và outbound guards hiện có trước cutover. Nút Chat hiện không được mặc định coi là công tắc tắt mọi automation khác. Nếu cấu hình hiện hữu khiến rollout gửi tin ngoài ý muốn, dừng gate production và trình thay đổi policy riêng, không lặng lẽ bật/tắt automation.

## 7. Acceptance criteria

| ID | EARS / kết quả bắt buộc |
|---|---|
| AC-01 | WHEN tin private inbound mới hợp lệ đã commit THE SYSTEM SHALL tự xử lý scoring không cần thao tác người dùng. |
| AC-02 | WHILE `chat-agent` stopped hoặc AI hội thoại off THE SYSTEM SHALL vẫn chấm Lead; không phát Chat reply từ đường scoring. |
| AC-03 | WHEN cùng input/tập rule/trạng thái lead THE SYSTEM SHALL cho cùng delta/stage/activity như scorer hiện tại, gồm fast reply, no-signal và stale guard. |
| AC-04 | WHEN tin mới tiếp theo có cùng tín hiệu THE SYSTEM SHALL giữ cumulative semantics, không áp dụng cửa sổ 30 ngày. |
| AC-05 | WHEN duplicate delivery/restart sau commit THE SYSTEM SHALL không cộng hai lần hoặc tạo hai lead. |
| AC-06 | WHEN message rollback hoặc broker tạm ngừng THE SYSTEM SHALL không có điểm cho message chưa commit và giữ intent đã commit để giao sau. |
| AC-07 | WHEN worker bật THE SYSTEM SHALL giữ điểm/lịch sử cũ, không seed intent từ DB cũ hoặc nhận history/reconciliation làm tin live. |
| AC-08 | WHEN Sale A/B truy cập list/detail/activity/context/count/export THE SYSTEM SHALL giữ scope hiện tại và chặn đọc lead chỉ thuộc page người còn lại. |
| AC-09 | WHEN lead của A tăng thành Nóng THE SYSTEM SHALL giữ owner A; không gán Sale B do ít bận hơn. |
| AC-10 | THE SYSTEM SHALL không expose thao tác recompute lịch sử qua `/rescore` hoặc orchestrator batch; seed defaults chỉ có tám mã. |
| AC-11 | WHEN Chat gRPC/RAG gặp lỗi THE SYSTEM SHALL vẫn chấm được bằng SQL + classifier/fallback + RabbitMQ; lỗi classifier phải quan sát được. |
| AC-12 | WHILE passive hoặc Lead riêng stopped THE SYSTEM SHALL không gọi LLM/chấm điểm; pending work không được ACK như completed. |

Mục tiêu vận hành bình thường: p95 từ commit message tới terminal evaluation < 60 giây, đo thật bao gồm query delay outbox và classifier; không hứa realtime đồng bộ. Metrics tối thiểu: pending tuổi lớn nhất, applied/skipped theo reason, retry/error, latency; log ID/metadata, không text/token.

## 8. Tương thích và ngoài phạm vi

Retire `LeadBatchRescorer.RescoreTenantAsync`, route `/api/leads/rescore`, các alias orchestrator `batch_score`/`rescore`/`score_all`; `prioritize` chuyển sang truy vấn sắp xếp không mutation. Payload cũ phải báo unsupported rõ ràng, không fallback sang cộng điểm. Tách provision rule khỏi batch class để không mất seed-defaults. Frontend hiện không có nút rescore nên không tạo task xóa nút giả định.

Giữ manual assignment/lifecycle/activity và thao tác điều chỉnh theo event hiện có; đây không phải recompute lịch sử. Không sửa classifier/prompt/weights, thiết kế lại CRM, sửa TLS Chat/Qdrant hoặc thực hiện toàn bộ SPEC-17. Không chấm lại khi đổi rules. Không thêm lịch chấm theo 30 phút: Lead chạy theo từng tin mới; lịch 30 phút đã bàn trước là worker tri thức khác.

## 9. Rollout và rollback

Các gate trong PLAN gồm SQL/RabbitMQ thật, hai Sale/hai page, kiểm tra outbound side effects, restore-verified backup và baseline release. Gỡ hook scoring Chat và bật consumer mới trong cùng release để không chạy song song.

Cutover drain raw queue dưới ingest pause, set activation một lần, deploy active rồi resume. Rollback dừng ingest, dừng consumer mới và giữ receipt/outbox; không hạ schema/destructive restore hoặc xóa điểm đã commit. Không tự bật lại Chat hook của binary cũ nếu nó có thể chấm các tin đã áp dụng; cần release rollback đã vô hiệu hook hoặc giữ worker mới off tới khi đối soát MessageId. Sau đó resume theo runbook đã kiểm thử.

## 10. Trạng thái hiện tại

- **Hoàn thành riêng:** provision/verify tám rule generic active cho tenant `default` trên production ngày 2026-11-05; xem [EVIDENCE](EVIDENCE.md).
- **Chưa thực hiện:** các thay đổi code/schema/queue/tests/cutover của SPEC-19. Chưa có bằng chứng Lead độc lập đã hoạt động.
- Tài liệu tự rà soát theo yêu cầu đã chốt; cần review kỹ thuật các gate trước implement. Không có quyết định sản phẩm còn treo để tự thêm cơ chế tính điểm mới.
