# SPEC-19 — Tiến độ từng task

**Ngày chuẩn bị:** 2026-11-05. **Workspace triển khai chuẩn:** `C:/Users/Admin/Documents/hoc/clawbot-worktrees/self-learning-lead-webhook`.
**Branch:** `feat/self-learning-lead-webhook`. **Spec:** [SPEC.md](SPEC.md). **Chi tiết kỹ thuật:** [PLAN.md](PLAN.md). **Bằng chứng:** [EVIDENCE.md](EVIDENCE.md).

**Giao theo đợt:** [IMPLEMENTATION-BATCHES](../IMPLEMENTATION-BATCHES.md) gom LS-01..17 thành L-A..L-F và điều phối với worktree Webhook. Batch được yêu cầu rõ có thể thực hiện nhiều task liên tiếp; mỗi lúc vẫn chỉ một IN_PROGRESS, kiểm gate từng task và dừng cuối batch hoặc khi có blocker.

Bản TASKS trong worktree tích hợp là nguồn tiến độ chuẩn. Root và worktree cũ `independent-lead-scoring` là snapshot. **Cập nhật26/11: LS-02..15 DONE local; LS-16 BLOCKED/PARTIAL sau chuẩn bị runbook/candidate.** LS-01 vẫn BLOCKED phần VPS, KL-14 live vẫn chưa đạt; không đóng thay các gate đó. LS-00 và BASELINE.json giữ provenance setup ở branch cũ; không làm lại hoặc carry code chưa review. Xem [LS1516-HANDOFF](LS1516-HANDOFF.md), [verification](LS1516-VERIFICATION.json).

## 1. Cách thực hiện

1. Đọc `.sdd/CONSTITUTION.md`, `.sdd/AGENTS.md`, SPEC, task được giao và phần T tương ứng trong PLAN tại worktree.
2. Kiểm tra `git status --short`, branch, baseline và evidence task trước. Chọn đúng task READY được yêu cầu hoặc task đầu của batch đã giao; chuyển thành IN_PROGRESS.
3. Làm trong phạm vi file/task; dùng test-first cho logic mới. Ghi lệnh và kết quả thật, phân biệt unit/fake với SQL/RabbitMQ thật và production.
4. Chỉ chuyển DONE khi mọi điều kiện hoàn thành của task đạt, diff được rà và `git diff --check` pass. Nếu thiếu hạ tầng/đầu vào, ghi BLOCKED kèm nguyên nhân và giữ task phụ thuộc TODO.
5. Ghi handoff theo mẫu cuối file; đưa task kế tiếp thành READY nếu đủ dependencies. Giao một task thì dừng sau task đó; giao batch thì làm tuần tự tới checkpoint cuối batch. Commit/push/deploy chỉ khi có yêu cầu tương ứng.

Giữ tám trọng số/cumulative/timestamp guard, scope Sale theo page và owner. Luồng chỉ chấm tin mới sau activation, độc lập Chat; không rescore/backfill. Không deploy các bước trung gian: chỉ release khi LS-15/16 đạt gate và người dùng yêu cầu LS-17.

Quyết định realtime chung: [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md) chốt một API active, dùng SignalR/Redis bridge hiện có, không Redis Backplane/Redis Streams. LS-01/LS-16 đối chiếu topology/cấu hình trong baseline/release; không kéo các task WH-07/WH-11 vào feature Lead hoặc làm scorer phụ thuộc push.

Status: `TODO`, `READY`, `IN_PROGRESS`, `DONE`, `BLOCKED`. Mỗi lần tối đa một IN_PROGRESS. Task chưa làm có dấu `—` trong cột evidence, không coi là đã pass.

## 2. Bảng tiến độ

| ID | Phase | Task nhỏ | Phụ thuộc | Status | Evidence |
|---|---|---|---|---|---|
| LS-00 | T0 | Tạo worktree, chuyển tài liệu, chụp baseline local | — | DONE | EVIDENCE §4; BASELINE.json; Domain Lead 27/27 |
| LS-01 | T0 | Đối chiếu source production và preflight owner/outbound | LS-00 | BLOCKED | EVIDENCE §7 local reconciliation giữ nguyên; §17/preflight26/11: SSH noninteractive exit255 authentication_failed;3named manifests không có trong các thư mục đã kiểm của canonical/root-reference. Chưa đọc production; LS0116-HANDOFF/PREFLIGHT ghi input cần bổ sung |
| LS-02 | T1 | Characterization tests quy tắc hiện tại | LS-01 | DONE | EVIDENCE §8: 15/15 ca characterization PASS (SQLite fixture + fake classifier); 1 test LlmScope_UsesLeadAgent đỏ cố ý; T1 cmd Domain 27/27 + Agents Lead 21/21 |
| LS-03 | T1 | Chuyển LLM scope scoring sang lead-agent | LS-02 | DONE | EVIDENCE §8: 1 dòng const chat-agent→lead-agent; LlmScope_UsesLeadAgent green; 16/16 + regression 21/21 + Domain 27/27 |
| LS-04 | T2 | Event contract, receipt/activation DDL và EF | LS-03 | DONE | EVIDENCE §9: 0127 replay-safe + DDL/EF parity trên SQL thật (2/2); receipt/activation unit 8/8; gate no-regression 35/35 + 16/16 + 21/21; 0 FK receipt (ID-only) |
| LS-05 | T2 | Provenance và intent tại ingest tin mới | LS-04 | DONE | EVIDENCE §10: ingestor provenance + eligible-only intent (receipt + `InboxMessageCommitted`), 3 producer wire + consumer forward; Domain eligibility matrix 13/13; kl14 SQL ingestor 8/8; gate Api PancakePolling\|Webhook 66/68 (2 pre-existing = baseline HEAD) |
| LS-06 | T2 | Đảm bảo message/event outbox cùng SQL transaction | LS-05 | DONE | EVIDENCE §11; LS06-HANDOFF/VERIFICATION; real SQL/RabbitMQ23/23, whole Infrastructure431/431; build0warnings/errors; scoped format/diff/cleanup đạt25/11 |
| LS-07 | T3 | Áp điểm và terminal receipt atomic | LS-06 | DONE | EVIDENCE §12; LS07-HANDOFF/VERIFICATION; SQL41/41 + parity37/37; backend3841pass/0fail/2existing skip; review/build/format/cleanup đạt25/11 |
| LS-08 | T3 | Chống giao trùng, concurrency và crash recovery | LS-07 | DONE | EVIDENCE §13; LS08-HANDOFF/VERIFICATION; SQL61/61 + parity37/37, final98/98; backend3861pass/0fail/2existing skip; review/build/format/cleanup đạt25/11 |
| LS-09 | T4 | Queue Lead riêng, DI host và Lead gate | LS-08 | DONE | EVIDENCE §14; LS0910-HANDOFF/VERIFICATION; checkpoint107/107, final Lead118/118; real SQL/RabbitMQ, policy/error/redrive/clean retry |
| LS-10 | T4 | Gỡ hook Chat, kiểm ma trận Chat/AI off | LS-09 | DONE | EVIDENCE §14; gỡ dependency/helper/call; Chat/AI matrix và failure regression; backend3881pass/0fail/2existing skip; review/build/format/cleanup đạt |
| LS-11 | T5 | Giữ owner đúng inbox khi tạo/tăng Lead | LS-10 | DONE | EVIDENCE §15; SQL owner/source/hot + reassignment/redelivery; final Lead149/149; review mutation RED2→GREEN2 |
| LS-12 | T5 | Kiểm quyền hai Sale/hai page và lifecycle side effects | LS-11 | DONE | EVIDENCE §15; worker/API cùng SQL, authenticated Sale A/B/Admin/SalesLead2/2; lifecycle6/6; OR-owner/outbound limits retained |
| LS-13 | T6 | Tách seed đúng tám rule, idempotent | LS-12 | DONE | EVIDENCE §15; SQL provisioner2/2: exactly8/repeat0, existing inactive/platform/custom preserved; no scoring |
| LS-14 | T6 | Retire rescore API/orchestrator và cập nhật callers | LS-13 | DONE | EVIDENCE §15; LS1114-HANDOFF/VERIFICATION; route absent GET404/POST405, aliases reject, prioritize read-only; backend3916pass/0fail/2existing skip; build/format/review/cleanup đạt |
| LS-15 | T7 | Nghiệm thu local với SQL/RabbitMQ thật | LS-14 | DONE | EVIDENCE §16; LS1516-HANDOFF/VERIFICATION:2492pass/0fail/2existing skip; normal100 p95=40.669s, slow20 p95=39.102s; OS restart2/2; build/format/review/cleanup đạt; API chỉ filter T7 |
| LS-16 | T7 | Review release, runbook cutover/rollback và health gate | LS-15 | BLOCKED | LOCAL REHEARSAL DONE26/11:63/63 SQL consumer tests, actual COPY_ONLY backup/restore + replay0126/27, full Release AgentService passive, deployment contracts và cleanup verified. LS16-LOCAL-REHEARSAL/VERIFICATION. Chỉ production release inputs còn BLOCKED; local không cần SSH |
| LS-17 | T7 | Deploy, activation và smoke production khi được yêu cầu | LS-16 + yêu cầu triển khai | TODO | — |

**Hiện tại26/11/2026:** **LS-02..15 DONE local; LS-01 BLOCKED; LS-16 BLOCKED/PARTIAL; LS-17 TODO.** L-B/L-C/L-D DONE local, L-A và L-E còn gate. Acceptance [LS1516-HANDOFF](LS1516-HANDOFF.md)/[VERIFICATION](LS1516-VERIFICATION.json) giữ2492pass/0fail/2existing skip từ lượt trước, không rerun trong preflight mới. [LS0116-HANDOFF](LS0116-HANDOFF.md), [PREFLIGHT](LS0116-PREFLIGHT-20261126.json), EVIDENCE §17 ghi lần thử production mới thất bại xác thực, không phải lỗi health. Còn3 task Lead và28task ba roadmap. Không commit/push/deploy/activation/provider changes.

**Checkpoint local-first tiếp theo26/11:** [LS16-LOCAL-REHEARSAL](LS16-LOCAL-REHEARSAL.md)/[VERIFICATION](LS16-LOCAL-VERIFICATION.json), EVIDENCE §18: publish336files, actual SQL restore + passive full AgentService và63/63tests đạt,0skip. Đây là lượt local riêng, không cộng với2492 cũ. Production gates để sau; không dùng LS-01 để chặn lại local rehearsal đã hoàn tất.

## 3. Phạm vi và điều kiện hoàn thành từng task

Các đường dẫn trong phần này tương đối từ worktree. Paths Infrastructure/AgentService đã liệt kê đầy đủ ở PLAN §2; chỉ chỉnh file khác nếu chứng minh là caller bắt buộc của cùng task và ghi trong handoff.

### LS-00 — Chuẩn bị workspace

- **Deliverable:** worktree/branch riêng từ main, docs cần thiết, BASELINE.json metadata/hash không secrets; root dirty changes giữ nguyên.
- **Verify:** `git worktree list --porcelain`, branch/HEAD; so hash bản docs mang sang; Domain Lead tests baseline.
- **Done:** worktree tồn tại, Domain Lead 27 pass/0 fail/0 skip; chỉ docs thay đổi so với base. Production reconciliation chưa hoàn thành và thuộc LS-01.

### LS-01 — Reconcile baseline và preflight

- **Input:** BASELINE.json, PLAN T0, `docs/deployment/vps-2026-11-05.md`.
- **Files:** BASELINE.json, EVIDENCE.md; runtime patch chỉ được carry khi nguồn/hash đã đối chiếu. Giữ thay đổi LLM/KB chưa commit ở root ngoài scope.
- **Làm:** đối chiếu main d2d639e với commit production e3fbc01 và metadata `kb-schedule-metadata.json`; ghi rõ production poller/KB30m patch cần có. Khảo sát read-only owner/membership/shared contacts, queue/error backlog, warm-drip/hot schedule/outbound và readiness500.
- **Nguồn quan sát bổ sung:** [TRAFFIC](../17-webhook-realtime-inbox/TRAFFIC.md) ghi sample production16:13–16:19 ngày05/11: queue tăng,0 ACK trong mẫu, Qdrant timeout/file-limit errors. Đây là evidence chẩn đoán chưa đóng root cause hoặc gate; không dùng DB count cũ để kết luận traffic thấp.
- **Verify:** mỗi file baseline candidate có nguồn/reason/hash; test lại module bị carry patch. Không chạy migration, seed, rescore hoặc gửi tin khách.
- **Done:** có baseline tái tạo được cho feature, danh sách khác biệt với production và gate privacy/outbound rõ ràng. Nếu chưa có VPS/manifest thì ghi BLOCKED, không tuyên bố candidate deploy-ready.

### LS-02 — Chốt hành vi hiện tại bằng test

- **Files:** `tests/Clawbot.Agents.Tests/Lead/LeadAutoScorerTests.cs`, test `.csproj`; reuse Domain/engine/classifier tests. Runtime chưa thay thuật toán.
- **Làm:** characterization các ví dụ PLAN T1: một tin nhiều mã, lặp mã cùng tin, hai tin cùng signal, fast-reply-only, mốc5phút, no-signal, stale/equal timestamp, score>100, customer/lost.
- **Verify:** các test behavior baseline pass với scorer cũ; expectation trọng số từ SPEC, không tính expected bằng chính implementation.
- **Done:** có kết quả command T1, score/stage/audit parity được khóa; regression test scope mới để LS-03 xử lý riêng.

### LS-03 — Cấu hình LLM thuộc Lead

- **Files:** `src/agents/Clawbot.AgentService/Services/LeadAutoScorer.cs`, test LS-02.
- **Làm:** test scope `lead-agent` đỏ trên code cũ, đổi `ScoringAgentCode` đúng một nơi; giữ classifier/fallback, lookup rule và scoring semantics.
- **Verify:** test scope pass, toàn bộ LS-02 giữ pass; model/budget/config đi theo tenant + Lead, không hardcode provider/key.
- **Done:** red/green và diff nhỏ có evidence. Hook Chat vẫn chưa gỡ ở bước này.

### LS-04 — Contract và schema additive

- **Files:** hai contract SharedKernel theo PLAN T2; hai entity Lead evaluation/activation; `deploy/migrations/0127_independent_lead_scoring.sql`; DbContext và hai EF configuration mới.
- **Làm:** giữ old raw event constructor đọc được queue cũ; thêm Source/AcceptedAt, event TenantId/MessageId; receipt PK tenant/message, activation NULL/off; không quét messages cũ.
- **Verify:** contract tests; SQL Server cô lập apply migration/rollback failure; DDL/EF columns/indexes/check states khớp. Receipt ID-only không chặn raw retention.
- **Done:** schema tương thích dữ liệu cũ, activation chưa bật, không rule/score mutation; chưa sửa consumer/Chat hook.

### LS-05 — Tin mới và durable intent tại ingest

- **Files:** `ChannelMessageIngestor.cs`, `ChannelInboundMessageConsumer.cs`, poller/HTTP webhook/Meta producers liệt kê trong PLAN T2; tests provenance/ingest.
- **Làm:** overload source/acceptedAt; publisher nội bộ đặt timestamp một lần; pending intent chỉ cho live/private/inbound hợp lệ sau activation. Persist event cùng context, trước notifier; old overload vẫn Inbox-compatible.
- **Verify:** live eligible có pending; legacy/null/history/reconciliation, group/echo/comment/empty-text, SentAt trước activation và duplicate ingest không tạo công việc scoring khác. Event giả/sai tenant không làm scorer tự tạo intent.
- **Done:** provenance/eligibility đúng trên DB test. Atomic delivery qua broker chỉ được claim sau LS-06.

### LS-06 — Transactional outbox đúng scope

- **Files:** `DomainEventDispatchInterceptor.cs`, `DependencyInjection.cs`, ingest/notifier failure handling; `CommittedMessageOutboxSqlServerTests.cs`.
- **Làm:** scoped publisher cùng context, EF consumer outbox ở ingest receive endpoint, bus outbox ở direct HTTP. Kiểm DI cycle; phân biệt SaveChanges với commit ngoài của consume transaction.
- **Verify:** SQL/RabbitMQ thật: commit, rollback, broker down/up, publish enlist khác scope, notifier failure, raw delivery duplicate. Failure trước commit giữ pending raw work, không event mồ côi.
- **Done:** có regression đỏ/xanh và actual commit/outbox evidence. SQLite/mocks không thay gate này.

### LS-07 — Atomic scoring và receipt

- **Files:** `LeadAutoScorer.cs`, `LeadMessageScoringConsumer.cs` mới, Agents test compile links/consumer tests.
- **Làm:** tải đúng persisted MessageId; classify trước transaction khóa dài; apply rule cũ, audit, terminal receipt và lifecycle outbox trong transaction ngoài. Consumer chưa đăng ký bus cho tới LS-09.
- **Verify:** asked_price=9, no-signal/stale/retention skip, lỗi cuối transaction rollback cả mọi lần flush điểm trước đó; tenant mismatch không mutation.
- **Done:** receipt không completed trước score commit; parity LS-02 giữ nguyên. Không dùng “latest inbound” thay tin đang xử lý.

### LS-08 — Retry/concurrency không cộng hai lần

- **Files:** worker/scorer LS-07, SQL consumer integration tests.
- **Làm:** application lock tenant/contact với parameters và timeout10s; reload receipt/lead/rules trong transaction, retry context sạch có giới hạn. Giữ timestamp guard cũ.
- **Verify:** hai delivery cùng MessageId, hai worker cùng contact, crash trước commit và sau commit/trước ACK, two-message cùng/khác timestamp. Duplicate sau commit không gọi classifier hoặc Touch lần nữa.
- **Done:** một committed adjustment/receipt cho logical message; giới hạn race manual/import-create ngoài worker được ghi, không thêm unique contact toàn CRM.

### LS-09 — Queue và đăng ký đúng host

- **Files:** consumer/definition LS-07, `src/agents/Clawbot.AgentService/Program.cs`, shared `DependencyInjection.cs`, registration/consumer tests.
- **Làm:** callback bus registration chỉ AgentService nhận consumer Lead; queue durable `lead-message-scoring`, EF consumer outbox, concurrency1, retry1/5/15s rồi error. Model/gate/tracing dùng Lead.
- **Verify:** API không declare/consume endpoint Lead; passive không consume; stopped/budget failure không ACK completed. Redrive kỹ thuật giữ MessageId/terminal receipts.
- **Done:** endpoint chạy độc lập raw ingest/Chat, pending work và error observability có evidence; chưa promote production.

### LS-10 — Ngắt dependency khỏi Chat

- **Files:** `ChatAgentGrpcService.cs`, consumer tests; thêm callers chỉ nếu `rg` phát hiện cần.
- **Làm:** gỡ `_leadScorer`, constructor arg, call và `TryAutoScoreLeadAsync`; giữ reply/debounce/AI toggle behavior.
- **Verify:** ma trận Chat ON/OFF × AI hội thoại ON/OFF đều Lead score; Chat gateway throw/Qdrant unavailable vẫn scoring; Lead worker không gửi reply hoặc bật Chat. Test riêng Chat giữ behavior cũ.
- **Done:** tìm caller scorer không còn điểm gọi từ Chat; đủ AC-01/02/11 local. Deploy sau này phải đi cùng queue mới để tránh gap/double scoring.

### LS-11 — Owner đúng page

- **Files:** scorer/consumer, `LeadBecameHotConsumer.cs`, `LeadOwnerScopeTests.cs`.
- **Làm:** AssignedTo là Sale membership hợp lệ thì giữ; else Sale duy nhất trong inbox; ambiguous/null không chọn ít bận toàn tenant. Lead có owner không đổi khi score tăng.
- **Verify:** A có nhiều lead hơn B, lead từ pageA lên hot vẫn ownerA; inbox ambiguous không gánB ngoài page; notification không broadcast lead tới Sale ngoài scope.
- **Done:** cùng inbox được giữ ở create/warm/hot/retry; policy lead nguồn khác giữ hiện trạng.

### LS-12 — Quyền hai Sale và lifecycle side effects

- **Files:** `LeadScopeResolverTests.cs`, `LeadsEndpointsTests.cs`, owner/notification tests; runtime permission queries chỉ sửa khi có regression cùng scope.
- **Làm:** fixture A/B mỗi người một page, lead tạo qua worker. Test list/detail/activity/context/count/export, guessed ID, owner lệch membership/shared contact, Admin/SalesLead read-all.
- **Verify:** Sale không đọc lead chỉ thuộc page người còn lại; hot không chuyển owner; scoring không tự bật drip/Chat. Kiểm cấu hình lifecycle/outbound hiện hữu trước kết luận an toàn rollout.
- **Done:** quyền và lifecycle có evidence; unresolved shared-contact/privacy/outbound issue là blocker triển khai, không tự redesign CRM.

### LS-13 — Seed đúng tám rule

- **Files:** `LeadScoringRuleProvisioner.cs` mới, `LeadBatchRescorer.cs`, DI, seed-defaults endpoint và tests.
- **Làm:** tách `EnsureDefaultRulesAsync` sang provisioner dùng defaults hiện có, bỏ seed `sends_dm`; giữ batch class tạm đến khi LS-14 gỡ hết callers.
- **Verify:** tenant trống seed8; lần hai tạo0; rule có sẵn không overwrite; không tạo lead hoặc đổi điểm.
- **Done:** API seed không còn phụ thuộc batch class; eight-rule/idempotency tests pass, không chạy seed production để kiểm thử.

### LS-14 — Retire recompute lịch sử

- **Files:** route rescore/adapter/tool schema/seeder/DI/callers và tests liệt kê ở PLAN T6.
- **Làm:** gỡ route batch; old batch aliases báo unsupported không mutation; prioritize chỉ sort/read. Xóa batch class sau caller cuối; cập nhật default instructions, giữ custom tenant prompt.
- **Verify:** route đã gỡ (GET404/POST405 do ASP.NET method matching), adapter không âm thầm fallback cộng điểm; search old names chỉ còn rejection/tests/docs. Kiểm frontend thực tế, không tạo/xóa nút giả định.
- **Done:** không còn đường recompute lịch sử; create/list/lifecycle/manual assignment/event score không hỏng. Giữ code compatibility tests cho payload cũ.

### LS-15 — Kiểm thử tích hợp đầy đủ

- **Files:** tests/evidence trong phạm vi đã implement; runtime chỉ fix regression xác định từ SPEC.
- **Làm:** chạy build và các lệnh T7; nghiệm thu SQL/RabbitMQ thật new-only/duplicates/restart/outage, Chat off và hai page. Đo commit→evaluation p95 ở tải đại diện.
- **Verify:** mọi AC có evidence; ghi aggregate failures và isolated reruns riêng. Không gọi bộ unit tests là E2E production.
- **Done:** gate local đạt, p95 được đo/so mục tiêu60s; chưa deploy. Thiếu test infrastructure phải ghi BLOCKED.

### LS-16 — Review và chuẩn bị release

- **Files:** release manifest/runbook/evidence; SPEC/PLAN/audit nếu actual implementation cần cập nhật.
- **Làm:** rà diff đúng baseline, DDL additive/off, outbound/privacy, rollback binary không Chat scoring hook; kiểm tra health500 và backup/restore readiness. Viết exact cutover pause/drain/activation/resume từ PLAN T7.
- **Verify:** diễn tập rollback trên môi trường cô lập giữ receipt/score/activation và không double-score; candidate không mang unrelated runtime patches/secrets.
- **Done:** review/runbook và gates sẵn sàng, blockers production được đóng bằng evidence; chờ yêu cầu deploy cho LS-17.

### LS-17 — Production cutover

- **Input:** LS-16 DONE và yêu cầu triển khai production từ người dùng.
- **Làm:** backup restore-verified mới, migration activation off, passive smoke; pause/drain old ingest; set cutoff một lần; promote release gỡ hook cũ/consumer mới, resume. Giữ Chat off nếu đang off.
- **Verify:** quan sát tin inbound mới được phép, SQL/API/UI hai Sale, metrics và error queue; không tự gửi tin khách. Không backfill/rescore/restore toàn DB khi rollback code.
- **Done:** evidence chứng minh Lead scoring khi Chat off, page scope đúng, không double-score và production gate đạt; ghi release/backup/activation IDs sanitized.

## 4. Handoff bắt buộc sau mỗi task

Thêm một entry trong EVIDENCE.md theo thứ tự, rồi cập nhật hàng task tương ứng:

```text
Task ID / thời điểm / worktree branch + HEAD
Status: DONE hoặc BLOCKED
Files thay đổi và outcome đạt được
Lệnh verify + exit code + passed/failed/skipped; local/fake/SQL/production phân biệt
AC đã chứng minh và giới hạn còn lại
Commit ID nếu người dùng đã yêu cầu commit; nếu chưa thì ghi uncommitted
Task tiếp theo READY hoặc dependency đang chặn
```

Checkpoint L-E26/11: phần local hoàn thành, batch chưa DONE vì LS-16 còn blocker. Còn **3 task Lead: LS-01, LS-16, LS-17**. Tiếp theo cần đóng preflight LS-01 và các đầu vào LS-16 trong [RELEASE-RUNBOOK](RELEASE-RUNBOOK.md); LS-17 giữ TODO, chỉ triển khai khi được yêu cầu riêng. Không tự bắt đầu Webhook hoặc đóng KL-14 live.
