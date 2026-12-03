# SPEC-17 — Task nhỏ cho Pancake Webhook và Inbox hai chiều

**Worktree triển khai chuẩn:** `C:/Users/Admin/Documents/hoc/clawbot-worktrees/self-learning-lead-webhook`.
**Branch:** `feat/self-learning-lead-webhook`. **Ngày chuẩn bị:** 2026-11-05.
**Thiết kế/chi tiết code:** [PLAN.md](PLAN.md). **Hợp đồng vendor:** [RESEARCH.md](RESEARCH.md).
**Worktree tích hợp và các đợt thực hiện:** [IMPLEMENTATION-BATCHES.md](../IMPLEMENTATION-BATCHES.md).

Bảng tại worktree tích hợp là nguồn tiến độ chuẩn; root và hai worktree cũ là snapshot. Ưu tiên Self-learning → Lead → Webhook; WH-01 chỉ làm sớm khi được giao rõ. WH-00/BASELINE.json giữ setup evidence ở branch cũ. Chưa implement runtime. Một API + SignalR/Redis bridge, không Redis Backplane/Redis Streams theo [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md). Auth/page coverage và profile tải chưa xác minh.

## 1. Thực hiện theo phiên hoặc theo đợt

- **Một phiên/một task:** người dùng chỉ định WH-xx; làm đúng task, ghi evidence, cập nhật status và dừng.
- **Một đợt:** người dùng chỉ định batch trong tài liệu phối hợp; thực hiện tuần tự các task của batch, kiểm tra gate từng task, dừng cuối batch. Có blocker thì dừng ở task đó, giữ task phụ thuộc TODO.
- Đọc `.sdd/CONSTITUTION.md`, `.sdd/AGENTS.md`, phần WH-T tương ứng của PLAN và entry task trước khi làm. Mỗi lúc một IN_PROGRESS; DONE phải có command/exit/result/diff review.
- Worktree tách source, không tạo thêm tài nguyên VPS. Commit/push/cấu hình Pancake/deploy được thực hiện khi có yêu cầu tương ứng; không deploy trạng thái trung gian chưa qua gate.
- Tái sử dụng contract/outbox của Lead theo WH-02; không khai báo event hoặc sửa interceptor lần thứ hai. Quy tắc điểm/owner/Sale của SPEC-19 được giữ.

## 2. Ledger

| ID | Parent PLAN | Deliverable | Phụ thuộc | Status | Evidence |
|---|---|---|---|---|---|
| WH-00 | Chuẩn bị | Worktree, context và baseline Channel tests | — | DONE | BASELINE.json; 10/10 Channel tests |
| WH-01 | WH-T03 prerequisite | Xác minh callback/auth/event coverage cho page thật | WH-00 | READY | — |
| WH-02 | Shared prerequisite | Reconcile delta production + nền Lead/Self-learning hiện có | WH-01 + LS-16 | TODO | — |
| WH-03 | WH-T01 | Normalizer, provider client, shared contracts | WH-02 | TODO | — |
| WH-04 | WH-T02 | Receipt/schema/dedup/client request keys | WH-03 | TODO | — |
| WH-05 | WH-T03 | Gateway/API route và xác thực đúng vendor | WH-04 | TODO | — |
| WH-06 | WH-T03 | Durable accept, receipt consumer và ACK nhanh | WH-05 | TODO | — |
| WH-07 | WH-T03 | Committed notification và automation intent riêng | WH-06 | TODO | — |
| WH-08 | WH-T04 | Persist tin Sale + handover trước gửi | WH-07 | TODO | — |
| WH-09 | WH-T04 | Outbound claim, unknown-send, echo | WH-08 | TODO | — |
| WH-10 | WH-T05 | UI trạng thái gửi và optimistic reconciliation | WH-09 | TODO | — |
| WH-11 | WH-T05 | SignalR authorization, reconnect và refetch | WH-10 | TODO | — |
| WH-12 | WH-T06 | Gate text hai chiều/end-to-end | WH-11 | TODO | — |
| WH-13 | WH-T07 | History sync phân trang + checkpoint | WH-12 | TODO | — |
| WH-14 | WH-T08 | API/UI lịch sử bằng cursor | WH-13 | TODO | — |
| WH-15 | WH-T09 | Reconciliation/rate limit/unknown-send | WH-14 | TODO | — |
| WH-16 | WH-T09 | Gỡ poller sau coverage và nguồn thay thế đạt gate | WH-15 | TODO | — |
| WH-17 | WH-T10 | Attachments schema và media-only inbound | WH-16 | TODO | — |
| WH-18 | WH-T11 | Lưu trữ/quyền và outbound media | WH-17 | TODO | — |
| WH-19 | WH-T12 | UI media, capability và trạng thái kết nối | WH-18 | TODO | — |
| WH-20 | WH-T06/13 | Load/backpressure/reconnect-storm test | WH-19 | TODO | — |
| WH-21 | WH-T13 | Review release + cutover/rollback/health gates | WH-20 | TODO | — |
| WH-22 | WH-T13 | Provider configuration + production cutover khi được yêu cầu | WH-21 + yêu cầu triển khai | TODO | — |

**Tiến độ:** 1/23 DONE là workspace setup cũ; 0 task feature implementation DONE. Theo master plan, Self-learning trước, sau đó Lead/Webhook; WH-01 chỉ làm sớm khi được giao rõ, runtime Webhook sau nền dùng chung đã review ở WH-02.

## 3. Các task nhỏ

### WH-00 — Workspace setup

- Branch từ main `d2d639e6b81c88b3cccd8d7bfbed54e2d5433cb2`, không mang runtime dirty patches hoặc credential từ root.
- `dotnet test tests/Clawbot.SharedKernel.Tests --filter "FullyQualifiedName~Channel" --logger "trx;LogFileName=webhook-baseline.trx" --results-directory .tmp/webhook-baseline --verbosity minimal`: exit0, 10 passed/0 failed/0 skipped.
- Hoàn thành khi worktree/context/hash và BASELINE.json được kiểm tra. Kết quả này không chứng minh Webhook/SQL/provider đã chạy.

### WH-01 — Hợp đồng thật và page coverage

- **Files:** RESEARCH.md, evidence ghi sanitized; chưa đổi middleware/runtime.
- Xác minh Settings → Tools → Webhook, subscription slots, Verify and Save request/response, header/signature thực, event tạo/sửa/xóa, owner echo và page `pzl_` đang dùng. Chỉ đọc tài liệu không đủ đóng gate live.
- **Done:** có hợp đồng/capture nguồn thật đã che dữ liệu và cách xác thực được review. HMAC trong repo chưa được tài liệu vendor chứng minh; nếu provider dùng cách khác, cần quyết định thiết kế/RFC theo Constitution trước code, không tắt auth để cho qua. Không bật callback/gửi tin thử cho khách khi chưa có chỉ định.

### WH-02 — Tích hợp nền dùng chung một lần

- **Files:** WORKSPACE.json, BASELINE.json, PLAN/evidence; chưa mở rộng tính năng webhook.
- Đối chiếu production/source manifest với candidate Self-learning/Lead LS-16 hiện có trong worktree tích hợp, chỉ reconcile delta; không nhập/cherry-pick lại code đã cùng branch. Nếu thực sự cần patch bên ngoài phải có nguồn/hash/review và `git apply --check`, giữ tài liệu và code đã nghiệm thu.
- **Done:** source candidate chứa đúng `InboxMessageCommitted`, Source/AcceptedAt, EF outbox scope/receipt Lead và scoring tests; không có contract trùng, không mất activation/owner logic. Không copy `bin/obj/.env` hay lấy thư mục worktree cũ bị deleted làm nguồn.

### WH-03 — Mapping và client dùng chung

- **Files/tests:** PLAN WH-T01; reuse shared contracts đã có, thêm phần Webhook còn thiếu.
- Chuẩn hóa external thread/sender/platform/attachments từ webhook và API; xử lý `HTTP200 success:false`, cursor thật/cursor lặp, token redaction. Test group/owner không ghi sai contact.
- **Done:** contract backward compatibility và normalizer/client tests pass; create/update event phân biệt, không dedup edit như create chỉ vì trùng message ID.

### WH-04 — Schema và identity

- **Files/tests:** PLAN WH-T02, SQL migration kế tiếp sau kiểm tra số thứ tự, DbContext/config/receipt entity.
- Scope external ID theo tenant+conversation; client key cùng payload idempotent, khác payload conflict; additive migration kiểm tra dữ liệu hiện hữu, không sửa migration cũ.
- **Done:** SQL Server thật: concurrent same key một row, cùng external ID khác conversation hai row, receipt rollback không outbox, edit không tạo Lead scoring intent thứ hai cho tin cũ.

### WH-05 — Xác thực và route

- **Files:** Gateway middleware/config và API Webhook endpoints; tests auth/route trong PLAN WH-T03.
- Hiện thực hợp đồng đã chốt ở WH-01, raw-body validation trước deserialize theo Constitution, tenant/page mapping; giới hạn body1MiB và lỗi413; không dùng token Page thay cho callback auth.
- **Done:** valid/invalid/missing/replay/bad tenant và Verify challenge đúng vendor đều được kiểm thử. Fixture tự ký chỉ là unit proof, không gọi là vendor-ready.

### WH-06 — ACK nhanh và xử lý nền

- **Files:** `PancakeWebhookService`, `PancakeWebhookConsumer`, DI và receipt/outbox tests theo PLAN WH-T03.
- HTTP chỉ validate/lưu receipt+outbox, 200 sau commit; SQL down503, broker down vẫn giữ intent; consumer chuẩn hóa và enqueue. Không chờ LLM/Qdrant/gửi tin trước ACK.
- **Done:** restart sau ACK xử lý cuối cùng đúng một message; delay được đo; queue retry/error có quan sát, retention raw receipt đúng chính sách.

### WH-07 — Subscriber và automation riêng

- **Files:** committed notifier/automation consumers và ingest theo PLAN WH-T03; dùng event Lead đã có.
- Queue notifier, Chat automation và Lead riêng; history/reconciliation giữ policy đã chốt, không kích hoạt AI bằng cách giả Source live. Outbox delay option1s được validate, đo tải SQL trước promote.
- Notification gọi `IInboxNotifier` theo host: API → SignalR trực tiếp; AgentService → Redis Pub/Sub bridge → relay tại API → SignalR. Một delivery chọn một đường; relay không phát vòng lại bus/bridge. Giữ một API active; không thêm backplane/Streams.
- **Done:** lỗi notifier/Chat/Redis không chặn lưu tin hoặc score; duplicate không nhân intent/bubble; passive không consume. Có test cả hai đường notifier và Redis outage, không coi queue ACK là browser ACK. Regression độc lập Lead từ SPEC-19 giữ pass.

### WH-08 — Tin Sale được lưu trước network call

- **Files/tests:** Inbox endpoints/contracts, message state methods, retry handler theo PLAN WH-T04.
- `clientMessageId` ổn định, persist pending+outbox+handover trước POST; trả202 và DTO status thật; same-key payload conflict409.
- **Done:** DB fail trước commit thì zero provider POST; hai request cùng key không tạo hai logical sends; Sale đúng inbox được gửi.

### WH-09 — Claim outbound và echo

- **Files:** outbound consumer/adapter/DI, SQL race tests PLAN WH-T04.
- Claim pending→sending commit trước gọi provider; success/failed/unknown; echo đến sớm/muộn phải ghép bằng ID/correlation đủ bằng chứng. Timeout không tự POST lặp.
- **Done:** tests provider accepted nhưng response mất, crash trước/sau POST, click retry đôi và echo đều không gửi trùng do blind retry; per-page quota và thứ tự hội thoại được giữ.

### WH-10 — UI delivery states

- **Files/tests:** frontend API/composer/cache và E2E PLAN WH-T05.
- Hiện pending/sending/sent/failed/unknown, giữ draft/key khi mất response, reconcile optimistic và event-before-response theo ID.
- **Done:** đổi hội thoại khi request đang chạy không ghi nhầm; double-click/reconnect không thêm bubble đôi; không hiển thị delivered/read nếu vendor chưa cung cấp.

### WH-11 — SignalR đúng quyền và khôi phục

- **Files:** InboxHub/notifier/relay, `useInboxRealtime.ts`, cache, E2E PLAN WH-T05.
- Reuse SignalR; một connection Inbox mỗi tab đang dùng, cleanup logout/unmount, backoff+jitter khi reconnect. Refetch list/count/detail từ DB sau reconnect; coalesce list/count invalidations thay vì refetch mỗi frame.
- **Done:** hai Sale/hai page không nhận event chéo; Sale không có membership không bị join admin group; đổi quyền có hiệu lực. Một API dùng Hub/client và Redis bridge hiện có theo RFC-003; không cấu hình backplane/Streams hoặc thêm raw WebSocket server. Redis/WebSocket gián đoạn rồi phục hồi: SQL không mất tin, UI tải bù đúng quyền/cursor, không bubble đôi hoặc vòng relay; không claim Pub/Sub replay.

### WH-12 — Gate text hai chiều

- **Files/tests:** PLAN WH-T06.
- Callback→SQL→queue→Inbox/Lead/SignalR, Sale→pending→provider fake→echo/status; fault injection broker/DB/network, auth/passive/Chat off.
- **Done:** WH-01..07/12/13 trong PLAN có evidence phần text; latency ACK/commit→UI và zero duplicate được đo, không gọi fake-provider test là live Zalo proof.

### WH-13 — Nhập lịch sử có checkpoint

- **Files/tests:** PLAN WH-T07, checkpoint migration/entity/config/job/endpoints.
- Duyệt cursor, lưu checkpoint sau batch commit, resume khi lỗi/ratelimit; Source history, không unread/AI/Lead scoring mới.
- **Done:** nhiều trang/restart/cursor lặp/rate429/cancel có progress thật; không đánh đủ lịch sử khi chỉ đọc trang đầu.

### WH-14 — Timeline phân trang

- **Files/tests:** PLAN WH-T08, API query và frontend timeline.
- Cursor ổn định `(sentAt,id)`, giới hạn trang, cuộn lên giữ vị trí, merge realtime đúng ID.
- **Done:** ít nhất10.000 tin có100 tin cùng timestamp, nhận tin mới lúc trang3, không trùng/thiếu; initial API không tải toàn bộ hội thoại.

### WH-15 — Reconciliation và bảo vệ quota

- **Files/tests:** PLAN WH-T09, reconciliation job/DI/Hangfire/checkpoint.
- 5phút/overlap15phút theo thiết kế cũ, đủ trang, per-page rate cap, backoff429; low priority hơn live/send. Khôi phục outage dài từ checkpoint, xử lý sending-stale/unknown bằng bằng chứng.
- **Done:** một page lỗi không block tất cả; không advance checkpoint giả; không POST lại chỉ vì tìm chưa thấy trong trang hạn chế. Giữ policy Lead/history hiện có; tin mới được bù nhưng không chấm là giới hạn cần chốt riêng nếu muốn đổi.

### WH-16 — Gỡ poller an toàn

- **Files/tests:** PLAN WH-T09: poller, registration, test coverage cũ và docs vận hành.
- Chuyển logic còn dùng, xóa service/vòng10s sau khi webhook coverage cho **mọi page sản xuất** và reconciliation đã đạt gate.
- **Done:** runtime/test search không còn poller cũ; page không hỗ trợ webhook được báo blocker/ngoại lệ cần duyệt, không lặng lẽ mất tin hoặc nói đã thay hoàn toàn.

### WH-17 — Nhận media-only

- **Files/tests:** PLAN WH-T10.
- Schema attachments0..n, normalization và transaction dedup; text có thể rỗng; edits không tạo bubble mới hoặc tăng điểm lại.
- **Done:** text+ảnh/media-only/replay/history đúng message/attachment count và quyền; không chuyển bytes file qua SignalR payload.

### WH-18 — Lưu và gửi file có quyền

- **Files/tests:** PLAN WH-T11: storage/endpoints/cleanup/outbound adapter.
- Size/MIME/capability, download có quyền, SSRF/redirect guard, object references/retention, timeout gửi theo cùng unknown-state policy.
- **Done:** tenant khác/URL private/MIME giả/file quá size/provider lỗi bị xử lý đúng; credentials/object signed URL không lọt logs.

### WH-19 — UI media

- **Files/tests:** PLAN WH-T12: attachments/composer/timeline/E2E.
- Preview/upload/cancel, giữ draft và client key khi mất response, hiển thị capability và pending/unknown thật.
- **Done:** nhận ảnh không text, gửi PDF/text+ảnh, từ chối file/reconnect sau upload không nhân message/upload/send.

### WH-20 — Kiểm tải và backpressure

- **Files:** test harness/evidence trong phạm vi PLAN WH-T06/13, [TRAFFIC.md](TRAFFIC.md).
- Dựa trên10 Sale dự kiến và số đo production: một API active, SignalR/Redis bridge, không backplane/Streams; thử20 tab, steady/burst, slow consumer/provider429, Redis/broker outage và reconnect đồng loạt. Thử riêng ingress không LLM và pipeline có classifier fake latency; LLM thật chỉ probe nhỏ được phép.
- **Done:** báo input/commit/ACK throughput, fan-out, CPU/RAM/socket/SQL/queue oldest, p95/p99 và drain time. Không claim một VPS chịu vô hạn vì queue durable; vượt ngưỡng phải backpressure rõ, không ACK mất dữ liệu.

### WH-21 — Review release và rollback

- **Files:** PLAN WH-T13/runbook/evidence, deployment scripts khi contract thực sự đổi.
- Review shared Lead integration, migrations, 10-Sale load profile, vendor coverage/auth, stable HTTPS, health và backup restore verification. Xác minh manifest/runbook đúng một API active phục vụ Hub, Redis bridge hiện có, không backplane/Streams theo RFC-003. Diễn tập cutoff/poller removal/receipt replay/unknown-send recovery.
- **Done:** mọi AC/SQL/provider/traffic gate có evidence và rollback compatible không double-score/send. Worktrees/code chưa tự tạo quyền deploy.

### WH-22 — Cutover production

- **Input:** WH-21 DONE và yêu cầu cấu hình provider/deploy production từ người dùng.
- Candidate passive không nhận user traffic/hub; quiesce/backup/migrate theo installer, cấu hình callback thật, verify test inbox có chỉ định, promote/resume đúng một API active; không chạy fast-poller cùng webhook mà thiếu dedup.
- **Done:** live receipt/SQL/SignalR/Sale scope và outbound states đúng; queue drain/unknown/error được theo dõi; lưu manifest/digests/backup/cutoff sanitized. Nếu deploy chung Lead, ghi cả evidence LS-17; không đánh DONE hai lần bằng giả định.

## 4. Handoff

Sau mỗi task/batch, ghi ID/status, branch+HEAD/patch hash, files, command+exit+passed/failed/skipped, data/provider mode, AC đã đạt, giới hạn/blocker và task READY kế tiếp trong evidence. Bản PLAN §12 giữ trạng thái parent tổng hợp: parent chỉ DONE khi các task con thuộc parent đều DONE.

Lệnh giao một task sau ưu tiên Self-learning/Lead: **“Implement WH-03 trong worktree self-learning-lead-webhook, chỉ task này; cập nhật evidence rồi dừng.”**
Lệnh giao một đợt: **“Implement batch W-B theo IMPLEMENTATION-BATCHES; kiểm gate từng task, dừng cuối batch hoặc khi gặp blocker.”**
