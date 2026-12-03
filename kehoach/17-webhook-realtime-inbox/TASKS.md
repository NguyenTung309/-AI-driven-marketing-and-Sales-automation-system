# SPEC-17 — Task nhỏ cho Pancake Webhook và Inbox hai chiều

**Worktree triển khai chuẩn:** `C:/Users/Admin/Documents/hoc/clawbot-worktrees/self-learning-lead-webhook`.
**Branch:** `feat/self-learning-lead-webhook`. **Ngày chuẩn bị:** 2026-11-05.
**Thiết kế/chi tiết code:** [PLAN.md](PLAN.md). **Hợp đồng vendor:** [RESEARCH.md](RESEARCH.md).
**Worktree tích hợp và các đợt thực hiện:** [IMPLEMENTATION-BATCHES.md](../IMPLEMENTATION-BATCHES.md).

Bảng tại worktree tích hợp là nguồn tiến độ chuẩn; root và hai worktree cũ là snapshot. Ưu tiên Self-learning → Lead → Webhook; WH-01 chỉ làm sớm khi được giao rõ. WH-00/BASELINE.json giữ setup evidence ở branch cũ. Đã implement phần chuẩn bị local W-A (normalizer/client), local persistence WH-04 đã hoàn tất; durable ingress/receipt consumer đã wired opt-in và nghiệm thu local27/11, mặc định chưa bật; xem [WA-LOCAL-HANDOFF](WA-LOCAL-HANDOFF.md) và [WH04-LOCAL-HANDOFF](WH04-LOCAL-HANDOFF.md). Một API + SignalR/Redis bridge, không Redis Backplane/Redis Streams theo [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md). Auth/page coverage và profile tải chưa xác minh.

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
| WH-02 | Shared prerequisite | Reconcile delta production + nền Lead/Self-learning hiện có | WH-01 + LS-16 | TODO | Local contract audit có trong WA-LOCAL-HANDOFF; chưa reconcile production/vendor |
| WH-03 | WH-T01 | Normalizer, provider client, shared contracts | WH-02 | TODO | Local foundation DONE26/11: normalizer/client/contracts và regression; parent còn gate WH-01/02, chưa DONE. WA-LOCAL-HANDOFF/VERIFICATION |
| WH-04 | WH-T02 | Receipt/schema/dedup/client request keys | WH-03 | TODO | Local persistence DONE26/11; WH04-LOCAL-HANDOFF/VERIFICATION. Parent/vendor/production gates remain open; not full WH-04 DONE. |
| WH-05 | WH-T03 | Gateway/API route và xác thực đúng vendor | WH-04 | TODO | — |
| WH-06 | WH-T03 | Durable accept, receipt consumer và ACK nhanh | WH-05 | TODO | Local acceptance DONE27/11; WH06-ACCEPTANCE-HANDOFF/VERIFICATION: opt-in HTTP200 after commit, real Rabbit/kill/replay, ACK timings. Default off; vendor/auth/gateway and production prerequisites remain open. |
| WH-07 | WH-T03 | Committed notification và automation intent riêng | WH-06 | TODO | DONE_LOCAL27/11; WH07-LOCAL-HANDOFF/VERIFICATION: independent notifier/Lead/Chat, durable schedule/claim, bounded relay, real SQL/Rabbit/Redis and crash-before/after-ACK acceptance. Vendor/production prerequisites remain open. |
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
| WH-18 | WH-T11 | Lưu trữ/quyền và outbound media | WH-17 | TODO | DONE_LOCAL phần [upload/download/cleanup](WH18-LOCAL-HANDOFF.md) và [gửi một ảnh qua adapter giả lập](WH18-OUTBOUND-LOCAL-HANDOFF.md). Chưa có adapter media Pancake thật hoặc bằng chứng live. |
| WH-19 | WH-T12 | UI media, capability và trạng thái kết nối | WH-18 | TODO | DONE_LOCAL UI gửi một ảnh: [WH19-LOCAL-HANDOFF](WH19-LOCAL-HANDOFF.md). Chưa xác minh Pancake thật hoặc gửi tài liệu/nhiều file. |
| WH-20 | WH-T06/13 | Load/backpressure/reconnect-storm test | WH-19 | TODO | PARTIAL_LOCAL: mixed và diag-ingress 20 tab pass; `full` và diag-pipeline mới vẫn fail drain 120 s. Đã đo tranh chấp `PK_InboxState`, chưa kiểm chứng bản sửa; gate DOM/reconnect của `full` chưa đạt. [WH20-LOCAL-HANDOFF](WH20-LOCAL-HANDOFF.md). |
| WH-21 | WH-T13 | Review release + cutover/rollback/health gates | WH-20 | TODO | PARTIAL_LOCAL: smoke 2/2, lifecycle installer giả lập và SQL backup/restore + replay tích hợp cùng build 1/1 pass. Còn WH-20 full, WH-01 live, đối soát LS-16/production và rehearsal migration/rollback giữa hai release bất biến. [WH21-RELEASE-RUNBOOK](WH21-RELEASE-RUNBOOK.md). |
| WH-22 | WH-T13 | Provider configuration + production cutover khi được yêu cầu | WH-21 + yêu cầu triển khai | TODO | — |

**Tiến độ:** 1/23 DONE là workspace setup cũ; 0 task feature implementation DONE. Theo master plan, Self-learning trước, sau đó Lead/Webhook; WH-01 chỉ làm sớm khi được giao rõ, runtime Webhook sau nền dùng chung đã review ở WH-02.

## W-A local checkpoint26/11

User duyệt tách phần local sau LS-16 rehearsal: normalizer/client và shared-contract regression đã hoàn tất; final-sharedkernel 260pass/0fail/0skip, postreview-infrastructure 454pass/0fail/15skip, final-api-related 114pass/0fail/0skip. Build/format/review/cleanup đạt. WH-01..03 giữ trạng thái gate chính thức trong bảng; không gọi local preparation là full W-A DONE. [Handoff](WA-LOCAL-HANDOFF.md) / [verification](WA-LOCAL-VERIFICATION.json). Callback/auth thật, production delta, source candidate release mới và durable ingress chưa được xác minh. Còn28task chính thức; không tăng/giảm count bằng checkpoint local.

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

## WH-04 local persistence checkpoint26/11

Local child complete; official WH-04 TODO, WH-T02/W-B PARTIAL. [Handoff](WH04-LOCAL-HANDOFF.md) / [verification](WH04-LOCAL-VERIFICATION.json). Receipt/outbox atomicity, scoped message identity, client request persistence and retention verified locally. No active ingress/send or vendor/production gate closed; remaining official tasks28.

## WH-06 local receipt processing checkpoint26/11

Approved local child complete: [handoff](WH06-LOCAL-HANDOFF.md) / [verification](WH06-LOCAL-VERIFICATION.json). Receipt consumer and atomic normalized outbox verified in isolated tests; no production registration. WH-05/06TODO, W-BPARTIAL;28official tasks remain.

## WH-06 acceptance checkpoint27/11

[Handoff](WH06-ACCEPTANCE-HANDOFF.md) / [verification](WH06-ACCEPTANCE-VERIFICATION.json): local technical acceptance complete; 20 new acceptance +151 API regression +520 Infrastructure =691pass/0fail/19skip (18existing,1child-only). Full solution build0warnings/errors; scoped format/review/owned-resource cleanup verified. Durable API/consumer are wired behind the same default-off startup flag, replacing the earlier test-only statement for current source. ACK p95/p99=73.7702/96.9385ms at64synthetic requests,concurrency4,one page,TestServer; not production SLA. Raw receipt retention remains30days; actual abrupt-process recovery and retry/error queue observed. Official WH-06 TODO, W-B PARTIAL,28official tasks remain: real Verify/auth/page coverage and production/source reconciliation unavailable. WH-07 is downstream, not a WH-06 prerequisite. No deployment/provider activation. Prior dated checkpoints/manifests remain historical.

## WH-07 local checkpoint27/11

[Handoff](WH07-LOCAL-HANDOFF.md) / [verification](WH07-LOCAL-VERIFICATION.json): DONE_LOCAL_PARENT_PARTIAL. Independent committed notifier, Lead and durable automation queues, SQL schedule/claim, provenance guards and bounded Redis relay complete locally. Accepted1986pass/0fail/12skip (full Infrastructure578, Agents860, SharedKernel260, API-related288); four WH07 acceptance cases are included, not additive. Real SQL/RabbitMQ/Redis, notifier failure and abrupt kill before/after ACK verified; no browser ACK or live provider claim. Official WH07 TODO/W-B PARTIAL and28official tasks unchanged; stop before WH08. Three owned containers/two owned databases removed;36baseline native database names and four original container IDs/StartedAt preserved. Earlier snapshots/source candidates remain historical.

## WH-08 local checkpoint27/11

[Handoff](WH08-LOCAL-HANDOFF.md) / [verification](WH08-LOCAL-VERIFICATION.json): DONE_LOCAL_PARENT_PARTIAL. Durable Sale acceptance, stable client keys/replay/conflict, atomic pending+handover+two outbox intents, actual DTO status/key and default-off legacy compatibility are complete locally. Direct WH08 cases19HTTP+13store+11Chat pass without skips; equal-clock Chat review finding closed by RED/GREEN. Accepted unique coverage4163pass/0unresolved/12skip across six solution test projects; API broad1632pass/2environment failures/5skip recovered by unchanged four-case WH07 replay, Agents isolated862/0/4; no single clean full API/solution invocation is claimed. Build0warnings/errors and scoped format/diff checks pass. Three current owned containers and their anonymous volumes, one retired owned volume and two owned databases cleaned;36baseline DB names/four original containers preserved. Official WH08TODO/W-CPARTIAL/remaining28 unchanged. Gate remains off; WH09 worker and WH10 compatible UI are downstream. No deploy/provider activation or automatic next batch.

## WH-09 local checkpoint 28/11/2026

[Handoff](WH09-LOCAL-HANDOFF.md) / [verification](WH09-LOCAL-VERIFICATION.json): DONE_LOCAL_PARENT_PARTIAL. Durable ordered delivery, attempt fencing, safe retry and exact echo reconciliation verified locally. Accepted unique coverage 4231 passed / 0 unresolved failed / 13 skipped across six projects; all 87 WH09-related cases passed. Infrastructure uses a complete green rerun; API full run plus affected-class replay is reconciled by stable test name, not a single green full API/solution invocation. Release build 0 warnings/errors; scoped format, whitespace and 149-file migration checks passed. Owned runtime resources removed, 36 baseline DB names and four original containers preserved; external baseline evidence retained after automatic approval review rejected recursive deletion. Both gates remain off. Official WH09 TODO, W-C PARTIAL and 28 official tasks remain. Newer user authorization starts the four-role automatic remaining-batch loop after this checkpoint; prior stop-after-batch instructions remain historical. No deploy/provider activation.

## WH10 local checkpoint —28/11/2026

DONE_LOCAL_PARENT_PARTIAL: [handoff](WH10-LOCAL-HANDOFF.md) / [verification](WH10-LOCAL-VERIFICATION.json). Fresh independent86PASS/0fail/0skip plus27retained KB/sessionPASS separately hash-verified; both scoped review axes PASS/0open after passive-denial correction. Build/strict11lint/diff/visual/source/resource audits pass. Official WH10TODO/W-CPARTIAL/28remaining unchanged; gates off. Automatic loop may continue WH11 after final handoff/hash reconciliation. No backend/provider/production acceptance or deployment.


## WH11 local checkpoint —28/11/2026

DONE_LOCAL_PARENT_PARTIAL: [handoff](WH11-LOCAL-HANDOFF.md) / [verification](WH11-LOCAL-VERIFICATION.json). Fresh independent22backend+1bridge+152browser PASS/0fail/0skip (separate invocations), both scoped reviews PASS/0open. Current-SQL audience, JWT expiry, session-generation privacy, bounded connection recovery and GET-start denial fencing accepted locally. Build/scopedformat/strictlint/diff/visual/source/resource audits pass; global lint has one unchanged warning. Exact owned runtime removed;30baseline containers/36DB preserved. Official WH11TODO/W-CPARTIAL/28remaining/default-off unchanged. Automatic current-model loop continues WH12; no production/provider/deploy.

## WH12 local checkpoint - 28/11/2026

DONE_LOCAL_PARENT_PARTIAL: [handoff](WH12-LOCAL-HANDOFF.md) / [verification](WH12-LOCAL-VERIFICATION.json). Final 7/7 E2E/composition; separate 5/5 registration and 152/152 mock-browser. Timing, builds, scoped format/lint, independent reviews and owned-resource cleanup pass. Official WH-12 TODO, W-C PARTIAL and 28 official tasks remain. No live provider, deploy or WH-13 start.

## WH13 local checkpoint - 29/11/2026

DONE_LOCAL_PARENT_PARTIAL: [handoff](WH13-LOCAL-HANDOFF.md) / [verification](WH13-LOCAL-VERIFICATION.json). SQL Server and fake provider: 15,600 unique messages; zero provider POST, live outbox/automation or Lead evaluations. Focused Infra 84/84; API 65/65 with isolated Hangfire SQL; full solution build 0 warnings/errors. WH-13 official stays TODO, default off, 28 official tasks remain; Pancake live index behavior not verified. WH-14 not started.

## WH14 local checkpoint - 29/11/2026

DONE_LOCAL_PARENT_PARTIAL: [handoff](WH14-LOCAL-HANDOFF.md) / [verification](WH14-LOCAL-VERIFICATION.json). API and SQL 59/59; mock browser 127/127. SQL traversal: 10,000 unique historical IDs, 100 same-timestamp rows, a new head at page 3 and initial response capped at 50. Official WH-14 remains TODO; no release, production or WH-15 work.

### WH-15-LOCAL checkpoint

DONE_LOCAL_PARENT_PARTIAL: [handoff](WH15-LOCAL-HANDOFF.md). Isolated SQL Server and fake Pancake: 79/79 Infrastructure and 9/9 API, with zero failed or skipped in the targeted runs; solution build clean. Official WH-15 stays TODO; production cursor/quota and deep-thread throughput remain unverified. WH-16 and the poller are unchanged.

### WH-16-LOCAL preparation checkpoint — 29/11/2026

DONE_LOCAL_PARENT_PARTIAL: [handoff and live acceptance matrix](WH16-LOCAL-HANDOFF.md). Silent group backfill runs inside the history discovery transaction and is scoped to the owning tenant/platform/page/inbox. Isolated SQL Server and fake Pancake: 64/64 Infrastructure, 9/9 API, clean solution build. Official WH-16 stays TODO: production coverage and WH-15 live evidence are missing. Poller/service registration unchanged; WH-17 not started.

### WH-17-LOCAL — inbound media slice

DONE_LOCAL_PARENT_PARTIAL: [handoff](WH17-LOCAL-HANDOFF.md). Receive, persist and read attachment metadata locally; official WH-17 prerequisite and status unchanged. No media edit/remove, outbound, storage/download or cutover.
