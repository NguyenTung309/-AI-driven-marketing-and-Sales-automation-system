# SPEC-18 — Task nhỏ Self-learning, ưu tiên triển khai trước

**Workspace chuẩn:** `C:/Users/Admin/Documents/hoc/clawbot-worktrees/self-learning-lead-webhook`.
**Branch:** `feat/self-learning-lead-webhook`. **Ngày:** 2026-11-05.
**Yêu cầu:** [SPEC.md](SPEC.md). **Chi tiết file/code/tests:** [PLAN.md](PLAN.md). **Điều phối ba chức năng:** [IMPLEMENTATION-BATCHES](../IMPLEMENTATION-BATCHES.md). **Evidence:** [EVIDENCE.md](EVIDENCE.md).

Người dùng ưu tiên Self-learning trước Lead/Webhook. Luồng này đọc SQL hiện có, giữ job30 phút; không đợi webhook, Lead consumer hay contract committed-event mới. Owner echo chưa xác minh giữ `unknown_owner`. Không thay quy tắc scoring hoặc tự bật AI reply để thu thập dữ liệu.

## 1. Quy trình thực hiện

1. Đọc hướng dẫn dự án, SPEC/PLAN và task; kiểm branch/HEAD/status, baseline và dependency. Worktree tích hợp là nguồn tiến độ duy nhất; root/hai worktree cũ là snapshot.
2. Một phiên làm một task hoặc batch K được giao rõ, tuần tự mỗi task. Một lúc chỉ một IN_PROGRESS trên cả ba ledger.
3. Test-first theo PLAN; mock/parser, SQL thật, provider pilot và production ghi riêng. Thiếu hạ tầng/nhãn pilot ghi blocker ở đúng gate, không đánh fake test là live-ready.
4. DONE khi gate task đủ evidence, diff review và whitespace check; cập nhật parent checkbox chỉ khi mọi task con tương ứng xong. Dừng đúng cuối task/batch.
5. Giữ V2 off tới rollout, lịch30 phút và scope tenant/inbox. Không reset/stash, seed/migrate dữ liệu người dùng, commit/push/deploy hoặc thay cấu hình provider từ một lệnh giao task tài liệu/local.

## 2. Ledger

| ID | Parent PLAN | Deliverable | Phụ thuộc | Status | Evidence |
|---|---|---|---|---|---|
| KL-00 | Workspace | Worktree tích hợp, context, baseline KB Domain | — | DONE | EVIDENCE §1; WORKSPACE.json; 35/35 baseline |
| KL-01 | T0 | Baseline production/source, dữ liệu vai trò và test DB | KL-00 | DONE | KA-BASELINE.md; EVIDENCE §2 |
| KL-02 | T1 | Domain/DDL/EF và human gate | KL-01 | DONE | EVIDENCE §3; SQL replay/EF/Domain |
| KL-03 | T2 | Episode/context và input hash deterministic | KL-02 | DONE | EVIDENCE §4/5; full solution3468 pass/2 skip |
| KL-04 | T3 | Policy versioned và loại policy khỏi RAG | KL-03 | DONE | EVIDENCE section7; KB-VERIFICATION; full solution3505 pass/2 existing skip |
| KL-05 | T3 | Selection năm nhóm, schema/evidence và review | KL-04 | DONE | EVIDENCE section7; KB-VERIFICATION; full solution3505 pass/2 existing skip |
| KL-06 | T4 | SQL ledger claim/lease/checkpoint/terminal atomic | KL-05 | DONE | EVIDENCE section7; KB-VERIFICATION; full solution3505 pass/2 existing skip |
| KL-07 | T4 | Workflow V2, lịch30 phút, feature off và DI | KL-06 | DONE | EVIDENCE section7; KB-VERIFICATION; full solution3505 pass/2 existing skip |
| KL-08 | T5 | Gom câu hỏi cùng nghĩa và gap lifecycle | KL-07 | DONE | EVIDENCE section8; KC-VERIFICATION; local/real SQL/full backend suite |
| KL-09 | T6 | Dedup tri thức, full-module merge, base-version gate | KL-08 | DONE | EVIDENCE section8; KC-VERIFICATION; local/real SQL/full backend suite |
| KL-10 | T7 | API/DTO và quyền nguồn tenant/inbox | KL-09 | DONE | EVIDENCE section9; KL10-VERIFICATION; HTTP/real SQL/full backend |
| KL-11 | T7 | UI evidence/gap và trạng thái duyệt/deploy | KL-10 | DONE | EVIDENCE section10; KL11-VERIFICATION/HANDOFF; build/lint/24 browser tests/full mock regression |
| KL-12 | T8 | Retention, counters và giới hạn tải/cost | KL-11 | DONE | EVIDENCE section11; KL12-VERIFICATION/HANDOFF; full backend3602pass/2existing skip; SQL retention20/20 |
| KL-13 | T9 | Nghiệm thu local/SQL và regression | KL-12 | DONE | EVIDENCE section12; KL13-VERIFICATION/HANDOFF; backend3603pass/2existing skip;24browser |
| KL-14 | T9 | Pilot provider và kiểm reply độc lập | KL-13 | BLOCKED | KL14-20261117-HANDOFF/CONTINUATION-VERIFICATION: policy/probe/staged runner + HTTP/replay/retrieval guards implemented; local/SQL verified, live profile/baseline/rates và full pilot còn thiếu |
| KL-15 | T9 | Review candidate, release/rollback runbook | KL-14 | TODO | — |
| KL-16 | T9 | Rollout/quan sát production khi được yêu cầu | KL-15 + yêu cầu triển khai | TODO | — |

**Tiến độ ngày16/11/2026:** KL-00..13DONE; KL-14PARTIAL/BLOCKED. Backend3639pass/2existing skip,36offline mới,24browser và35case LLM capture verified. Scope tenant0/25; embedding/retrieval/independent replies chưa đạt. K-E/T9partial, KL-15/16TODO, V2off. Xem EVIDENCE section13 và KL14-VERIFICATION/HANDOFF.

**Cập nhật17/11/2026:** tiếp tục implement KL-14 bằng multi-agent; sửa policy schema, thêm probe và runner capture→human review→approve, giữ V2off ngoài test. Xem [handoff mới](KL14-20261117-HANDOFF.md) và [runbook](KL14-RUNBOOK.md). KL-14 chưa DONE; kết quả local/SQL không thay provider/retrieval/reply thật. Kết quả16/11 bên trên là lịch sử, policy mới chưa có tỷ lệ scope live mới.

**Kiểm chứng cuối17/11:** backend3695pass/0fail/2existing skip; build0warnings/errors; scoped format8C#,140SQLguard/diff check pass;57baseline hashes không đổi. Review độc lập đóng5Important tooling findings. Đã dọn2containers/2volumes/suiteDB riêng và xác minh không còn; chưa chạy live provider/Qdrant, frontend/coverage không rerun. [Manifest17/11](KL14-20261117-VERIFICATION.json) ghi rõ PARTIAL_BLOCKED và các gate tiếp theo.

**Continuation17/11 mới nhất:** thêm HTTP-attempt observer, reconstructed-host replay và retrieval/citation controls; focused54pass, fresh Infrastructure398pass/0fail/0skip. Aggregate3730pass/2existing skip ghép Infra mới với5suite source không đổi của full run trước; không phải full solution rerun. Build0warnings/errors, format9C#/diff check pass;57baseline/corpus giữ nguyên, fixture SQL tự dọn và inventory0remaining. Review độc lập đóng1Important usage finding. [Manifest continuation](KL14-20261117-CONTINUATION-VERIFICATION.json) là source-lock mới nhất; live Qdrant/provider/replay/quality và cost vẫn chưa đạt.

## 3. Task cards

### KL-00 — Chuẩn bị workspace

- Branch từ main `d2d639e6b81c88b3cccd8d7bfbed54e2d5433cb2`, không copy runtime dirty patches/env từ root hoặc code feature chưa review từ worktree khác.
- Baseline: `dotnet test tests/Clawbot.Domain.Tests --filter FullyQualifiedName~KbSuggestionTests --logger "trx;LogFileName=kb-baseline.trx" --results-directory .tmp/kb-baseline --verbosity minimal`.
- **Done:** worktree/branch/context đã kiểm tra; 35 passed/0 failed/0 skipped. Chưa proof SQL/provider/new feature; provenance tại WORKSPACE.json.

### KL-01 — Baseline vừa đủ cho Self-learning

- **Files:** WORKSPACE.json, EVIDENCE; source/config chỉ carry patch đã xác minh, hash/reason rõ.
- **Làm:** PLAN T0; đối chiếu main với source production e3fbc01 + KB30m metadata; xác nhận cron30 phút, options/prompt/config và pipeline suggestion hiện có. Chụp schema migration/role/status/tenant/inbox bằng mẫu đã redact. Test database phải cô lập; owner echo thiếu SenderUserId giữ unknown_owner. Không cần thực hiện task Lead/Webhook để đóng baseline.
- **Done:** baseline candidate tái tạo được, danh sách file allowed/carry, số migration và test commands xác định; known Qdrant/health ghi riêng. Không sửa adapter hoặc auto-reply để tạo dữ liệu. Không xóa/hạ thấp human/retrieval gate vì source chưa đủ.

### KL-02 — Domain, schema và human gate

- **Files/tests:** PLAN T1, `KbLearningCandidate`, `KbSuggestion`, DDL/EF/DbContext và Domain tests.
- **Làm:** viết RED human override, state/retry/dead/lease; implementation tối thiểu; additive DDL và verifier. `0126` chỉ dự kiến, kiểm số trống theo release thực tế rồi cập nhật references; không tạo cả schema Lead/Webhook.
- **Done:** Domain và migration verifier pass, mapping/checks/index khớp. Apply/replay thật và claim race được chứng minh tiếp ở KL-06; không gọi Domain tests là SQL proof.

### KL-03 — Chọn episode và input fingerprint

- **Files/tests:** PLAN T2, builder/models/limits và `ConversationEpisodeBuilderTests`.
- **Làm:** sort `(SentAt,Id)`, gap30 phút, idle15 phút, tối đa40 tin/12.000 ký tự; nối trả lời muộn chỉ khi đủ bằng chứng; giữ nhiều tin Sale. Filter sent/redacted/role, boundary thiếu thì context_incomplete. Canonical input hash gồm scope/roles/status/text/policy/config, không gồm giờ chạy.
- **Done:** fixtures dương/âm theo PLAN pass gồm unknown_owner, 41 tin, thiếu đầu nguồn, cùng timestamp, thứ tự enumeration khác; không đổi raw message/memory hoặc cần event mới.

### KL-04 — Policy được version hóa

- **Files/tests:** phần policy PLAN T3, provider/provision asset/script và ActiveKbVersionResolver/catalog.
- **Làm:** policy `system-kb-learning-v2` có select/group/consolidate/merge/review; tenant/model resolve hiện có, provision idempotent parameterized vào test DB. Policy không vào RAG/catalog tri thức kinh doanh; missing policy không fallback V1 khi V2 đã bật.
- **Done:** policy SQL/config tests và exclusion pass; không hardcode prompt literal C#, không provision production hoặc in credential.

### KL-05 — Selection và reviewer đủ bằng chứng

- **Files/tests:** phần SelectAsync/review PLAN T3; KnowledgeDistiller, ContentReviewer, validator và tests.
- **Làm:** năm nhóm với ca dương/âm; propose/observe/skip phân biệt lỗi provider/null; validate IDs/role/order/điều kiện, redact đầu vào/ra, prompt injection, repair tối đa3 lượt.
- **Done:** không coi Sale luôn đúng hoặc model tự tạo ID/đáp án; missing answer đi observe, unknown_owner/conflict giữ human. Tests V1/compression không bị thay expectation để né regression; đây là fake/schema proof.

### KL-06 — Ledger/checkpoint bền vững

- **Files/tests:** store và SQL tests PLAN T4, schema KL-02.
- **Làm:** upsert hash, claim/renew/CAS lease, checkpoint selection/vector, finish suggestion+ledger cùng transaction; claim commit trước LLM, không khóa DB qua network. Apply/replay migration trong DB cô lập.
- **Done:** hai DbContext một claim thắng, stale lease không commit, restart/retry/dead bounded, rollback không để suggestion mồ côi. Thiếu SQL fixture thì giữ gate chưa đạt, không dùng InMemory thay SQL proof.

### KL-07 — Workflow và tích hợp job30 phút

- **Files/tests:** service/job/options/Hangfire/DI và workflow tests PLAN T4.
- **Làm:** V2 off mặc định; `RunForTenantAsync` chọn một nhánh V1 hoặc V2; pipeline redact→hash→claim→selection→checkpoint→output; fixture điều khiển materialize. Giữ cron `*/30 * * * *`, timezone Việt Nam và passive. Nhánh materialize phải dùng safety cuối cùng KL-09 trước enable thật.
- **Done:** cùng input/restart không tăng calls đã checkpoint; đáp án mới đổi hash; retry review không gọi lại selection; tenant lỗi không chặn tenant khác; V2 off giữ V1. Task này chưa chứng minh toàn bộ workflow KB live; KL-08/09 còn là gate bắt buộc.

### KL-08 — Câu lặp và gap lifecycle

- **Files/tests:** PLAN T5, grouper/store/service và tests semantic/gap.
- **Làm:** ít nhất3 conversation/7ngày cùng inbox/điều kiện; embedding config/fingerprint, exact fallback nếu hash/degraded; cosine shortlist0,88 + LLM xác nhận, không gộp bắc cầu. Không đáp án tạo gap; đáp án mới supersede gap sau commit mới thành công.
- **Done:** khác khóa/inbox/thời điểm không gộp; count do code tính; provider lỗi không giả semantic complete; cache không gọi lặp. Mục tiêu chất lượng provider vẫn đợi KL-14.

### KL-09 — Bảo toàn KB và khóa base-version

- **Files/tests:** PLAN T6, distiller/materializer/endpoints và SQL/API tests.
- **Làm:** dedup theo facts/conditions/op/target; full module thay vì excerpt500 ký tự, cap60.000; human flag OR không bị model gỡ; deployed base check dưới khóa trước approve/version mutation. Không giữ SQL lock lúc embedding.
- **Done:** base đổi trả409 giữ pending; historical/null giữ compatibility; concurrent approvers không ghi đè, embed fail không báo deployed; input mới cùng câu hỏi có đáp án khác không bị dedup cũ chặn. Chạy lại KL-07 tích hợp materializer thật; V2 vẫn off tới rollout.

### KL-10 — API/DTO và quyền nguồn

- **Files/tests:** phần backend PLAN T7, access service, gap/suggestion endpoints, DTO và API integration tests.
- **Làm:** reuse IUserInboxResolver/ApplyInboxScope; tenant/inbox nguồn, legacy null inbox phải resolve trước trả snippet; pagination cap200; gap không chứa answer/vector/exception nội bộ.
- **Done:** hai Sale/hai inbox không thấy/approve/reject chéo; thiếu quyền403, tenant khác404/empty; không biến sourceInboxId thành quyền RAG theo page.

### KL-11 — UI evidence và khoảng trống

- **Files/tests:** phần frontend PLAN T7 và E2E mocks.
- **Làm:** năm nhãn/legacy, điều kiện/lý do cần người/evidence có quyền, gap riêng không nút duyệt đáp án; validate DTO shape. Giữ draft khi409, embed/deploy502 không báo đã đưa vào kho.
- **Done:** V1/V2/empty/forbidden/gap/409/502 UI, build và Playwright pass; fixture mock không gọi là live-provider evidence.

### KL-12 — Retention và vận hành có giới hạn

- **Files/tests:** PLAN T8; retention/store/service counters và regression tests.
- **Làm:** purge source-derived text/vector theo nguồn tối đa30ngày, giữ hash terminal chống replay; inbox fairness/cap50, semantic cap20; theo dõi cost/tokens/time/error không PII. Dùng resolver/cost scope sẵn, không tạo hệ thống budget chung mới.
- **Done:** nguồn xóa không còn snippet hoặc vector, nhiều nguồn purge đúng phần, gap mất evidence không tiếp tục hiện text; tải/bounded calls đo trên fixture, không khẳng định quota provider thật đã đạt.

### KL-13 — Nghiệm thu tích hợp local

- **Kế hoạch triển khai:** [KL-13-IMPLEMENTATION](KL-13-IMPLEMENTATION.md), đã thực thi; kết quả tại [KL13-HANDOFF](KL13-HANDOFF.md) và [KL13-VERIFICATION](KL13-VERIFICATION.json).
- **Files/tests:** các suite T1..8 và evidence PLAN T9.
- **Làm:** Domain/Agents/Infrastructure/API/frontend, SQL transaction/race/restart/retention, migration verifier và diff check; test không có Lead worker/webhook vẫn chạy V2 được từ SQL. Giữ guards Chat và policy module exclusion.
- **Done:** AC có local/fake/SQL evidence; failure aggregate và rerun riêng, coverage floor repo. Chưa có provider thật thì chỉ local verified.

### KL-14 — Pilot chất lượng provider

- **Files:** bộ pilot đã ẩn danh và evidence T9; prompt fixes chỉ có regression rõ.
- **Làm:** người phụ trách gán nhãn25 mẫu dương/10 âm, provider test thật; đo precision>=90%, không sai scope/mất điều kiện trong bộ pilot; independent reply evaluation trước/sau và module linked đúng ChatAgent.
- **Done:** metrics/errors/cost/time và nguồn nhãn kiểm tra được; không lấy output model làm chuẩn. Thiếu provider/test labels thì BLOCKED tại đây, giữ V2 off, không gọi production-ready.

### KL-15 — Candidate và rollback runbook

- **Files:** evidence/manifest/runbook theo T9; update docs theo actual source.
- **Làm:** review source từ KL-01, health/Qdrant, backup/restore verification, additive migration, policy provision, activation off, rollback V2 về V1 và rollback KB version riêng nếu đã publish sai. Candidate chỉ mang thay đổi đã review và giữ một API active/SignalR bridge theo RFC-003.
- **Done:** candidate/runbook local-ready + provider pilot đạt và blockers production ghi rõ; nếu health còn lỗi, giữ release blocked. Không tự deploy. Cho phép sang LS-01 kiểm delta khi candidate đã đủ review, không cần KL-16 đã deploy.


**KL15-LOCAL checkpoint28Nov2026:** SQL backup/actual separate restore/0126 replay/V2-off to V1 rehearsal and source candidate/runbook implemented; DONE_LOCAL_PARENT_PARTIAL after independent56unique passes/0fail/0skip, two review findings fixed, scoped re-review and root audit. See [handoff](KL15-LOCAL-HANDOFF.md), [verification](KL15-LOCAL-VERIFICATION.json), [candidate](KL15-LOCAL-CANDIDATE.json), [runbook](KL15-RELEASE-RUNBOOK.md). Official KL14 BLOCKED/PARTIAL, KL15 TODO/partial, KL16 TODO;28 official remaining unchanged. No rollout/provider activation.

### KL-16 — Rollout production khi được yêu cầu

- **Input:** KL-15 DONE và yêu cầu rollout.
- **Làm:** release/backup/migration/provision/activation theo runbook; giữ tenant human flag, không ép job hoặc tự gửi tin khách để lấy kết quả. Theo dõi hai lượt30 phút qua một restart; kiểm pending không vào RAG, duyệt mẫu được chỉ định và xác minh retrieval/reply.
- **Done:** production evidence cron/candidate/suggestion/gap/health/cost và rollback; chưa đủ quan sát thì chưa đánh DONE. Tắt V2 không tự hoàn tác KB đã publish; không destructive restore schema/data.

## 4. Handoff

Ghi task/status, thời điểm, branch+HEAD/patch hash, files, lệnh/exit/passed/failed/skipped, lớp bằng chứng, AC đã chứng minh, giới hạn và next READY vào EVIDENCE.md. Commit chỉ ghi nếu đã được yêu cầu; mặc định uncommitted. Một task DONE không thay thế gate của task khác.

Lệnh tiếp tục: **“Implement KL-14 trong worktree self-learning-lead-webhook, chỉ task này; kiểm đầu vào pilot trước provider, ghi evidence rồi dừng.”** Đọc KL14-HANDOFF/KL14-VERIFICATION, AC matrix và PLAN T9; giữ manifests lịch sử, kiểm delta source cuối. Không làm lại KL-00..13 hoặc tự triển khai production; pilot chỉ chạy khi nhãn/rubric/config đã đủ.
