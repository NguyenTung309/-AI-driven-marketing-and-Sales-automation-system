# Independent Lead Scoring — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: dùng `superpowers:executing-plans` để thực hiện tuần tự từng task. Đọc [SPEC](SPEC.md) trước khi code. Chỉ dùng sub-agent nếu người dùng yêu cầu. Các bước dưới đây mô tả toàn phase; trạng thái thực tế theo TASKS.

**Goal:** Tự chấm Lead theo tin mới ngay cả khi Chat Agent tắt, giữ scoring rules và scope Sale hiện tại.

**Architecture:** Ghi intent và `InboxMessageCommitted` bằng SQL outbox cùng transaction lưu message. Queue Lead riêng trong AgentService gọi lại scorer hiện có dưới cấu hình `lead-agent`; terminal receipt, điểm và audit commit cùng nhau. Chat tiếp tục debounce/guards hiện tại nhưng không gọi scorer.

**Tech Stack:** .NET 8/C# 12, EF Core 8, SQL Server 2022, MassTransit 8.3.1/RabbitMQ đã có, xUnit/FluentAssertions/NSubstitute và các host hiện tại.

**Spec:** [SPEC.md](SPEC.md). **Ngày lập:** 2026-11-05. **Cập nhật 2026-11-26:** `PARTIALLY IMPLEMENTED — LS-02..15 DONE local; LS-16 BLOCKED/PARTIAL`. Gate26/11:2492pass/0fail/2existing skip (5full suites + API filter T7); normal100 p95=40.669s, slow20 p95=39.102s; OS restart2/2. LS-01 VPS và KL-14 live giữ blocker; chưa release/deploy/activate. Xem [TASKS](TASKS.md), [LS1516-HANDOFF](LS1516-HANDOFF.md).

## Global Constraints

- Backend .NET 8/C# 12; database Microsoft SQL Server 2022; giữ dependency flow hiện có.
- DDL trong `deploy/migrations/` là nguồn schema; EF chỉ ánh xạ. Không `EnsureCreated`, không sinh EF migration cho production.
- Không thêm dependency hoặc service triển khai mới; thêm dependency phải có RFC của dự án.
- Realtime giữ một API active + SignalR/Redis bridge hiện có theo [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md); không thêm Redis Backplane/Redis Streams. Lead queue/receipt độc lập notifier và Chat; phase Lead không phải task xây lại realtime của SPEC-17.
- Giữ tám trọng số, classifier/fallback, cumulative score, ngưỡng stage và timestamp guard tại SPEC §2.
- Chỉ tin mới sau activation; không backfill, reset điểm, rescore hoặc bổ sung nút chấm lại.
- Sale giữ membership/scope theo inbox, owner không chuyển sang Sale khác khi điểm tăng.
- Không ghi raw message/credential vào log, queue contract, tài liệu evidence hoặc Git.
- `Clawbot:StartupMode=passive` không consume. Tắt Chat không tắt ingest hoặc Lead consumer.
- Giữ dirty changes; không reset/stash/commit/push/deploy trong lượt lập tài liệu. Các bước deploy trong T7 là runbook cho lần được yêu cầu triển khai sau.

## 1. Baseline và worktree

Snapshot khảo sát: root `main` tại `d2d639e6b81c88b3cccd8d7bfbed54e2d5433cb2`, nhiều thay đổi LLM/KB/production chưa commit. Worktree Pancake hiện có tại `C:/Users/Admin/AppData/Local/Temp/clawbot-pancake-prod-20261017`, branch `fix/pancake-production-polling`, HEAD `e3fbc015cbab6c7b994d4a23c6f80232a8b1320c`. Release production khác baseline local; không coi HEAD nào là nguồn deploy nếu chưa so manifest.

**Worktree đã tạo ngày 2026-11-05:** `C:/Users/Admin/Documents/hoc/clawbot-worktrees/independent-lead-scoring`, branch `feat/independent-lead-scoring`, xuất phát từ main `d2d639e6b81c88b3cccd8d7bfbed54e2d5433cb2`. Chỉ mang tài liệu cần đọc; code và dirty runtime patches ở root không tự mang sang. Source metadata/hash nằm ở `BASELINE.json` trong cùng thư mục spec tại worktree. Đây là baseline chuẩn bị local, **chưa xác nhận bằng release production**.

**Cập nhật ưu tiên/workspace:** người dùng chốt Self-learning trước. Triển khai cả ba tại `C:/Users/Admin/Documents/hoc/clawbot-worktrees/self-learning-lead-webhook`, branch `feat/self-learning-lead-webhook`; worktree Lead cũ chỉ snapshot, LS-00/BASELINE.json là setup evidence lịch sử. Sau KL-15, LS-01 kiểm delta source/schema/config trên candidate Self-learning; không yêu cầu KL-16 đã deploy và không copy/cherry-pick lại code cùng worktree.

**Thực hiện theo task nhỏ:** [TASKS.md](TASKS.md) chia T0–T7 thành18 task LS-00..LS-17. LS-00 và LS-02..15 DONE local; LS-16 BLOCKED/PARTIAL; LS-17 TODO. LS-01 BLOCKED phần VPS preflight. Chỉ thực hiện task/batch được giao; local không chứng nhận release/production.

**Bổ sung chế độ batch:** theo yêu cầu mới có thể giao cả đợt L-A..L-F trong [IMPLEMENTATION-BATCHES](../IMPLEMENTATION-BATCHES.md); làm tuần tự từng task, kiểm gate và dừng cuối batch. Webhook reuse foundation Lead đã review trong cùng worktree tích hợp; không tạo hai bản contract/outbox cạnh tranh.

## 2. Bản đồ file và tác động

Các path rút gọn trong bảng có prefix ghi rõ; file “mới” chỉ tạo lúc implement task tương ứng.

| Task | Files | Trách nhiệm |
|---|---|---|
| T0/T7 | `docs/ai/testing/2026-11-05-independent-lead-scoring.md` mới | Baseline, test/deploy/rollback evidence; ghi actual date khi execute. |
| T1/T3 | `src/agents/Clawbot.AgentService/Services/LeadAutoScorer.cs` | Giữ rule application, tách classify khỏi transaction ngắn, dùng `lead-agent`. |
| T1/T3/T4 | `tests/Clawbot.Agents.Tests/Lead/LeadAutoScorerTests.cs`, `LeadMessageScoringConsumerTests.cs` mới; test `.csproj` | Compile-link service theo pattern sẵn có, parity và consumer behavior. |
| T2 | `src/shared/Clawbot.SharedKernel/Channels/InboxMessageCommitted.cs` mới; `ChannelInboundMessageReceived.cs` | Event ID và Source/AcceptedAt tương thích queue cũ. |
| T2 | `src/shared/Clawbot.Domain/Leads/LeadMessageEvaluation.cs`, `LeadScoringActivation.cs` mới | Receipt và activation; không chứa nội dung hội thoại. |
| T2 | `deploy/migrations/0127_independent_lead_scoring.sql` mới | DDL additive; kiểm tra số thứ tự trước tạo vì SPEC-18 dự kiến dùng 0126. |
| T2 | `src/shared/Clawbot.Infrastructure/Persistence/AppDbContext.cs`; `Persistence/Configurations/LeadMessageEvaluationConfiguration.cs`, `LeadScoringActivationConfiguration.cs` mới | DbSet/EF mapping khớp DDL; giữ filters tenant. |
| T2 | `src/shared/Clawbot.Infrastructure/Channels/ChannelMessageIngestor.cs` | Overload source/timestamp, message + pending intent + outbox atomic. |
| T2 | `src/shared/Clawbot.Infrastructure/Messaging/DomainEventDispatchInterceptor.cs`, `ChannelInboundMessageConsumer.cs`; `DependencyInjection.cs` | Publisher scope; EF consumer outbox raw ingest; forward provenance. |
| T2 | `src/api/Clawbot.Api/Services/PancakePollingService.cs`; `Endpoints/WebhookEndpoints.cs`, `MetaPageWebhookEndpoints.cs`; `src/shared/Clawbot.Infrastructure/Jobs/MetaCommentSyncJob.cs` | Đặt provenance từ producer tin cậy, không giả history thành live. |
| T2 | `tests/Clawbot.Infrastructure.Tests/Messaging/CommittedMessageOutboxSqlServerTests.cs` mới | SQL/RabbitMQ transaction và notifier failure; không dùng SQLite làm chứng minh atomic. |
| T3/T4 | `src/agents/Clawbot.AgentService/Services/LeadMessageScoringConsumer.cs` mới; `Program.cs` | Consumer/definition chỉ thuộc AgentService, lock/receipt/retry và tracing. |
| T4 | `src/agents/Clawbot.AgentService/Services/ChatAgentGrpcService.cs`; `src/shared/Clawbot.Infrastructure/DependencyInjection.cs` | Gỡ hook Chat và thêm callback bus registration tùy host. |
| T5 | `LeadAutoScorer.cs`, consumer mới; `src/shared/Clawbot.Infrastructure/Messaging/LeadBecameHotConsumer.cs` | Owner cùng inbox; không least-busy toàn tenant cho lead nguồn inbox. |
| T5 | `src/api/Clawbot.Api/Services/LeadScopeResolver.cs`; `Endpoints/LeadsEndpoints.cs`; `Services/LeadCsvService.cs` | Giữ quyền và rà mọi đường đọc; chỉ sửa nếu regression do worker mới. |
| T5 | `tests/Clawbot.Api.Tests/Services/LeadScopeResolverTests.cs`; `Integration/LeadsEndpointsTests.cs`; `tests/Clawbot.Infrastructure.Tests/Messaging/LeadOwnerScopeTests.cs` mới | Hai Sale/hai page, hot owner, notification recipients. |
| T6 | `src/shared/Clawbot.Infrastructure/Leads/LeadScoringRuleProvisioner.cs` mới; `LeadBatchRescorer.cs`; `DependencyInjection.cs` | Tách seed tám mã và retire batch recompute. |
| T6 | `src/api/Clawbot.Api/Endpoints/LeadsEndpoints.cs`; `src/agents/Clawbot.AgentService/Services/OrchestrationAgentAdapters.cs`; `Program.cs` | Route/DI/caller không còn recompute lịch sử. |
| T6 | `src/agents/Clawbot.Agents.Core/Orchestrator/Tools/ToolRegistry.cs`; `src/shared/Clawbot.Infrastructure/Identity/DevDataSeeder.cs` | Bỏ quảng bá batch khỏi schema/instructions; không tự rewrite prompt tenant đã chỉnh. |
| T6 | `tests/Clawbot.Api.Tests/Integration/LeadsEndpointsTests.cs`, `PostValidationSweepTests.cs`; `tests/Clawbot.Agents.Tests/Lead/LeadRescoreCompatibilityTests.cs` mới | Unsupported old operations, no mutation, seed idempotent. |
| T7 | SPEC-05, SPEC-17, SPEC-19, `.sdd/skills/lead-scoring.md`, `docs/spec-audit.md` | Handoff và trạng thái có bằng chứng. |

Frontend `src/frontend/clawbot-web/src/features/leads/LeadsPage.tsx` và `src/shared/api/leads.ts` chỉ rà để xác nhận không có rescore UI/call. Không tạo thay đổi frontend nếu không cần.

## 3. Contracts và dữ liệu đích

### 3.1. C# contracts

T2 tạo contract event đúng tên trong SPEC §4.1. Giữ interface ingest cũ; overload mới trong cùng file:

```csharp
Task<IngestResult> IngestAsync(Guid tenantId, ChannelMessage message, CancellationToken ct = default);
Task<IngestResult> IngestAsync(Guid tenantId, ChannelMessage message,
    string source, DateTimeOffset? acceptedAt, CancellationToken ct = default);
// Overload cũ forward legacy/null: Inbox vẫn hoạt động, Lead không coi là live.
```

T4 tạo consumer `IConsumer<InboxMessageCommitted>` concrete, chỉ có một entry point `Consume`. Reuse concrete `LeadAutoScorer` và `LeadAutoScoreInput`/`LeadAutoScoreOutcome`; không thêm generic workflow engine hay interface chỉ chuyển tiếp. Đọc input từ message ID của event, không truy vấn “tin mới nhất” để thay cho tin đang xử lý.

### 3.2. DDL/EF invariants

`lead_scoring_activation`: PK `tenant_id`, `enabled_at datetimeoffset NULL`; chưa có row hoặc NULL = chưa bật. Khởi tạo theo tenant đích qua cutover, không bulk seed lịch sử.

`lead_message_evaluations`:

```text
tenant_id uniqueidentifier NOT NULL
message_id uniqueidentifier NOT NULL
source nvarchar(32) NOT NULL
accepted_at datetimeoffset NOT NULL
received_at datetimeoffset NOT NULL
state nvarchar(16) NOT NULL CHECK IN ('pending','applied','skipped')
lead_id uniqueidentifier NULL
delta int NULL
reason_code nvarchar(64) NULL
processed_at datetimeoffset NULL
PRIMARY KEY (tenant_id, message_id)
INDEX (tenant_id, state, received_at)
```

Không FK receipt tới raw message để không chặn purge raw sau 30 ngày. Consumer kiểm tra tenant cả message, conversation, contact, inbox và lead trước ghi; message đã purge thì terminal skip `ineligible`/delta0, không gọi LLM hoặc tạo lại nội dung. Không cần global unique contact trên bảng `leads`. Giữ receipt ID-only sau purge để chống replay; không cascade-delete receipt chỉ vì message raw hết retention.

## 4. Task ledger

Tất cả task phụ thuộc T0; thứ tự T1 → T2 → T3 → T4 → T5 → T6 → T7. Đây là mô tả phase và chi tiết kỹ thuật; [TASKS.md](TASKS.md) là ledger thực thi từng task nhỏ. Chỉ đánh dấu hoàn thành khi có evidence; provision trọng số trong EVIDENCE là công việc riêng đã xong.

### T0 — Khóa baseline, scope và điều kiện vận hành

**Interface:** input workspace/release thực tế; output provenance và worktree đúng baseline. Không đổi runtime.

- [ ] Chạy từng lệnh PowerShell và ghi output không chứa secrets:

```powershell
git status --short
git rev-parse HEAD
git worktree list --porcelain
git diff --stat
```

- [ ] Đối chiếu source release/patch manifest production với hai checkout. Lưu danh sách patch cần mang sang branch implement; giữ nguyên LLM/KB dirty changes ngoài scope.
- [ ] Xác minh worktree đã tạo ở mục 1 và reconcile baseline trong LS-01. Chỉ apply patch đã đối chiếu bằng `git apply --check` rồi `git apply`; ghi hash/provenance. Không tạo lại worktree hoặc coi dirty patches ở root là đã có trong branch implement.
- [ ] Chụp read-only preflight: eight rules; owner/page memberships, contacts hiện ở nhiều inbox, existing duplicate leads; trạng thái queue/Chat/Lead, warm-drip và hot schedules/outbound guards. Không gọi rescore hoặc bật Chat để thử.
- [ ] Ghi rõ race manual-create/CSV/public-widget là hành vi ngoài worker hiện hữu. Chỉ dừng rollout khi preflight phát hiện vấn đề owner/privacy hoặc migration không an toàn; không tự merge dữ liệu.

**Gate:** review baseline đủ để tái tạo code deploy; known health/TLS/Qdrant không bị đánh dấu đã sửa.

### T1 — Characterization tests cho quy tắc hiện tại

**Files:** scorer, Agents test csproj + `LeadAutoScorerTests.cs`; reuse Domain/ScoringEngine/Keyword tests. **Interface:** cùng `LeadAutoScoreInput` và tập rules → outcome/audit tương đương.

- [ ] Compile-link `LeadAutoScorer.cs` vào Agents tests theo pattern `.csproj` hiện tại, inject classifier fake đúng allowed codes, clock cố định, cùng rules từ `LeadScoringDefaults.Rules`.
- [ ] Test các ca sau trên code hiện hữu trước refactor, kiểm tra score/stage/activity chứ không chỉ verify gọi mock:

```text
asked_price, không outbound: delta=9
asked_price xuất hiện hai lần trong cùng classification: delta=9
asked_price + asked_schedule: delta=19
hai tin asked_price có SentAt tăng dần: tổng=18
fast_reply-only gap=5 phút: tạo lead, delta=5
gap=5 phút + 1 tick: không có fast_reply
no-signal, chưa có lead: không tạo lead
no-signal, đã có lead: giữ score; TouchInboundActivity theo Domain
LastActivityAt >= MessageAt: không cộng điểm, không revive từ tin stale
score=69 + asked_price: hot=78; score=99 + asked_price:108
platform-specific/exact/alias: giữ kết quả LeadScoringEngine
customer/lost: so outcome và audit với Domain hiện hữu
```

- [ ] Thêm test expectation LLM scope `lead-agent`, chạy để thấy FAIL vì hiện dùng `chat-agent`; giữ các characterization khác PASS làm baseline.
- [ ] Thay riêng mã scope, chạy lại test tập trung. Chưa bật consumer hoặc đổi scoring gate tạo lead.

Ví dụ test parity chạy được với types hiện có, đặt trong class `LeadAutoScorerTests` cùng các ca async scorer ở trên:

```csharp
[Fact]
public void CurrentWeights_PriceAddsNine_AndScoreHasNoHundredCap()
{
    var tenantId = Guid.NewGuid();
    var now = DateTimeOffset.Parse("2026-11-05T09:00:00Z");
    var rules = Clawbot.Domain.Leads.LeadScoringDefaults.Rules
        .Select(r => Clawbot.Domain.Leads.LeadScoringRule.Create(
            tenantId, r.EventCode, r.Weight, null, now)).ToList();
    var decision = Clawbot.Agents.Core.Lead.LeadScoringEngine
        .Evaluate("asked_price", "zalo", rules);
    Assert.Equal(9, decision.Delta);
    var lead = Clawbot.Domain.Leads.Lead.Create(tenantId, Guid.NewGuid(), "zalo", now);
    lead.AdjustScore(99, "fixture", now);
    lead.AdjustScore(decision.Delta, "asked_price", now.AddMinutes(1));
    Assert.Equal(108, lead.Score);
    Assert.Equal("hot", lead.Stage);
}
```

```powershell
dotnet test tests/Clawbot.Domain.Tests --filter "FullyQualifiedName~Leads"
dotnet test tests/Clawbot.Agents.Tests --filter "FullyQualifiedName~LeadAutoScorerTests|FullyQualifiedName~LeadScoringEngineTests|FullyQualifiedName~KeywordLeadSignalClassifierTests"
```

**Gate:** rule parity có evidence; không dùng kỳ vọng mới “fast_reply không tạo lead”.

### T2 — Durable event và provenance tại thời điểm lưu tin

**Interface:** consume raw event/HTTP ingest → message + pending evaluation + committed-event cùng transaction; rollback không có event rời rạc.

- [ ] Tạo tests SQL/RabbitMQ thật cho: commit; rollback ngay trước commit; broker down lúc ghi; notifier throw sau commit; duplicate raw event; old event thiếu metadata; source history/reconciliation. Chạy trước sửa để ghi failure cụ thể.
- [ ] Dùng database/container test cô lập và schema DDL dự án; fixture dùng SQL/RabbitMQ client đã có, không thêm package chỉ để boot container. Credentials truyền qua env test được bảo vệ; không in connection string. Thiếu hạ tầng phải báo unverified, không chuyển SQLite để claim transaction pass.
- [ ] Tạo DDL/EF theo mục 3.2, activate mặc định NULL, không `INSERT ... SELECT messages` hoặc sửa điểm hiện hữu. Validate constraint và rollback transaction migration trên DB test.
- [ ] Mở rộng raw contract/ingest overload. Poller đặt Source/AcceptedAt khi queue lần đầu; direct webhook đặt AcceptedAt tại ingress; consumer forward nguyên metadata. Queue cũ `legacy/null` vẫn ingest bình thường nhưng không tạo evaluation.
- [ ] Lưu message mới, evaluation pending nếu đủ điều kiện và event bằng cùng context trước notifier. Minh họa luồng bắt buộc trong ingestor:

```csharp
// Sau AppendMessage, cùng scoped DbContext và SQL transaction.
if (eligibleForLead)
    db.LeadMessageEvaluations.Add(LeadMessageEvaluation.Pending(
        tenantId, msg.Id, source, acceptedAt!.Value, clock.UtcNow));
await publisher.Publish(new InboxMessageCommitted(tenantId, msg.Id), ct);
await db.SaveChangesAsync(ct);
// Notifier hiện có chạy sau commit; lỗi notifier không xóa evaluation/outbox.
```

`Pending` là factory T2 tạo trong entity mới; `eligibleForLead` phải triển khai đầy đủ SPEC §4.2, không dựa trên trạng thái Chat.

- [ ] Sửa `DomainEventDispatchInterceptor` để resolve scoped `IPublishEndpoint` tại scope sở hữu DbContext, không tạo event scope mới. Dùng lazy resolution trong `SavingChangesAsync` nếu constructor injection publisher tạo vòng DI. Test phải phát hiện publish enlist vào context khác và domain event rollback.
- [ ] Áp EF consumer outbox cho endpoint ingest để scoped publish trong consume transaction ghi cùng DB; bus outbox cho direct HTTP. Không đổi toàn bộ queue/consumer không liên quan. Giữ `QueryDelay` hiện có, đo trước tối ưu.
- [ ] Đường notifier hiện tại chỉ best-effort trong phase này: log lỗi sanitized, không throw lỗi notifier không phải cancellation làm abort consume transaction sau khi đã flush message/intent. Consumer outbox commit ở cuối handler; test phải phân biệt SaveChanges/commit thật. SPEC-17 sẽ chuyển notifier sang subscriber bền vững riêng; không kéo toàn bộ refactor notifier vào SPEC-19.
- [ ] Chạy SQL/RabbitMQ regression mới và test registration/schema contract bị ảnh hưởng. Kiểm tra broker trở lại giao đúng event, không cần gọi ingest lại.

```powershell
dotnet test tests/Clawbot.Infrastructure.Tests --filter "FullyQualifiedName~CommittedMessageOutboxSqlServerTests"
dotnet test tests/Clawbot.SharedKernel.Tests --filter "FullyQualifiedName~ChannelMessageTests"
dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~PancakePolling|FullyQualifiedName~Webhook"
```

**Gate:** SQL atomic proof, source semantics, API/AgentService scope đều pass; fake tests báo riêng.

### T3 — Áp điểm và receipt trong một transaction

**Interface:** pending MessageId → cùng scoring outcome hiện tại + terminal receipt, không cộng trùng.

- [x] Viết regression SQL cho double delivery, hai worker cùng contact, crash trước commit/ACK, retry sau concurrency exception, no-signal và stale-message. Cho hai tin timestamp khác nhau và cùng timestamp để chứng minh giữ guard cũ.
- [x] Tách phần classify và apply của concrete scorer để consumer có thể classify trước SQL lock, rồi apply cùng rule evaluation trong transaction ngoài. Không đổi input text thành cả hội thoại, không trộn nhiều tin theo debounce Chat.
- [x] Dùng application lock transaction theo `lead-score:{tenant:N}:{contact:N}` bằng command SQL **parameterized**, lock timeout 10 giây; âm return code là retryable failure. Không nối text tin khách vào SQL hoặc lock key. Lock trong cùng connection/transaction EF dùng để ghi điểm.

```text
BEGIN TRANSACTION
  sp_getapplock @Resource=parameter,
                @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000
  reload evaluation; if terminal => COMMIT/no-op
  load lead theo resolve hiện tại; load active rules
  apply existing no-signal/timestamp/delta/stage rules
  write owner nếu mới và resolve được trong inbox (T5)
  write terminal evaluation + lifecycle outbox
COMMIT
```

- [x] `SaveChangesAsync` nội bộ scorer không được kết thúc transaction ngoài trước terminal receipt. Thất bại cuối transaction rollback mọi lần flush trước đó; clear/recreate context khi retry. Không catch-and-return success như best-effort Chat cũ.
- [x] Khi apply không tăng điểm, terminal receipt lưu delta0 và reason; redelivery không gọi classifier/Touch lần hai. Receipt theo MessageId, không dedup hai tin khác nhau vì cùng nội dung.
- [x] Chạy lại characterization T1 và các test SQL concurrency/crash. Không bỏ timestamp guard để làm test “mọi tin cùng timestamp đều cộng” xanh.

**Gate:** điểm + audit + receipt atomic; hai worker không tạo hai lead do cùng pending stream; giới hạn race các create path ngoài worker được ghi rõ.

### T4 — Queue riêng, tách khỏi Chat và cấu hình đúng host

**Interface:** `InboxMessageCommitted` → Lead consumer trực tiếp; Chat vẫn debounce độc lập.

- [x] Tạo test ma trận dưới đây trước wiring, fake Chat gateway throw nếu worker đụng vào nó:

```text
Chat ON, AI hội thoại ON, Lead running => scoring; Chat dùng luồng cũ
Chat OFF, AI hội thoại ON, Lead running => scoring; không Chat reply
Chat ON, AI hội thoại OFF, Lead running => scoring; không Chat reply
Chat OFF, AI hội thoại OFF, Lead running => scoring; không Chat reply
Chat TLS lỗi/Qdrant không sẵn sàng => Lead vẫn chấm được
Lead stopped hoặc passive => không classify/apply, không ACK pending như completed
Tenant sai / message không có evaluation => không mutation
```

- [x] Consumer tải đúng message/conv/contact/inbox tenant; text lấy từ message đã lưu (`OriginalContent ?? Content`, cùng normalization hiện có). `MessageAt=message.SentAt`; outbound gần nhất có `SentAt <= MessageAt`, direction out; không lấy inbound mới nhất thay MessageId.
- [x] Đăng ký bus một lần. Bổ sung optional callback cho `AddInfrastructure` để AgentService đăng ký consumer; API giữ default không có consumer này:

```csharp
public static IServiceCollection AddInfrastructure(this IServiceCollection services,
    IConfiguration cfg, Action<IBusRegistrationConfigurator>? configureBus = null)
// Trong AddMassTransit, gọi configureBus?.Invoke(bus) trước ConfigureEndpoints.

builder.Services.AddInfrastructure(builder.Configuration,
    bus => bus.AddConsumer<LeadMessageScoringConsumer, LeadMessageScoringConsumerDefinition>());
```

- [x] Definition endpoint name `lead-message-scoring`, concurrency ban đầu1, retry1/5/15s, EF consumer outbox SQL Server cùng context. Rabbit queue durable; không phụ thuộc Chat status, conversation open/AI enabled hoặc response success. Gate/budget/model/traces dùng `lead-agent`.
- [x] Gỡ constructor dependency `_leadScorer`, `TryAutoScoreLeadAsync` và call trong `ChatAgentGrpcService` cùng release consumer. Không chạy hai scorer song song; không thay Chat TLS handler như một phần task này.
- [x] Bảo vệ Lead stopped/budget failure: throw lỗi có mã quan sát được, chưa terminal; retry hết vào `_error`, metric/alert. Runbook technical redrive chỉ giao lại MessageId chưa terminal, không reset receipt/score và không expose UI/API rescore.
- [x] Chạy tests consumer, DI registration cả API/AgentService và parity T1/T3. Chứng minh passive candidate không declare receive endpoint/consume queue Lead.

```powershell
dotnet test tests/Clawbot.Agents.Tests --filter "FullyQualifiedName~LeadMessageScoringConsumerTests|FullyQualifiedName~LeadAutoScorerTests"
dotnet test tests/Clawbot.Infrastructure.Tests --filter "FullyQualifiedName~Registration|FullyQualifiedName~Outbox"
```

**Gate:** không còn scorer caller từ Chat; API không steal message Lead; các tổ hợp Chat off vẫn scoring.

### T5 — Giữ owner/page và kiểm tra quyền Sale

**Interface:** message nguồn inbox A → Lead owner thuộc A hoặc unassigned; API scope hiện hữu tiếp tục bảo vệ Sale.

- [x] Fixture có Sale A/page A, Sale B/page B; B có ít lead hơn. Dùng message mới của mỗi page để tạo/tăng lead qua worker, không seed lead trực tiếp rồi coi là E2E worker.
- [x] Resolve owner mới từ `AssignedTo` nếu Sale membership hợp lệ, else Sale duy nhất trong inbox. Giữ owner lead có sẵn; case ambiguous để null, không chọn B từ tenant pool.
- [x] Trong `LeadBecameHotConsumer`, kiểm tra inbox nguồn khi owner null: không fallback least-busy toàn đội cho lead nguồn inbox. Resolve notification recipient trong cùng scope, không broadcast metadata cho Sale ngoài page. Lead nguồn khác không bị đổi chính sách assignment trong task này.
- [x] Chạy A/B list, guessed-id detail/activity/context, counts/export, notification và chuyển cold→warm→hot; A không đọc lead chỉ ở B; B không đọc lead chỉ ở A; Admin/SalesLead giữ quyền read-all. Test manual assignment có quyền vẫn như cũ.
- [x] Thêm cases owner lệch inbox, shared contact nhiều inbox, multi-member inbox. Ghi giới hạn OR-owner/membership hiện tại đúng thực tế; rollout bị chặn nếu preflight production có trường hợp lộ chéo, không tự đổi mô hình contact để test xanh.
- [x] Kiểm thử stage lifecycle không bật mới drip/schedule và scoring không gọi outbound. Kiểm tra settings/guards của automation đã cấu hình; nếu có outbound ngoài dự kiến, dừng production gate thay vì tự thay chính sách.

```powershell
dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~LeadScopeResolverTests|FullyQualifiedName~LeadsEndpointsTests|FullyQualifiedName~LeadCsvServiceTests|FullyQualifiedName~LeadOwnerScopeSqlTests"
dotnet test tests/Clawbot.Agents.Tests --filter "FullyQualifiedName~LeadOwnerScopeTests|FullyQualifiedName~LeadLifecycleScopeTests"
```

**Gate:** hai page giữ quyền và owner; không có bước auto-distribution mới.

### T6 — Bỏ recompute lịch sử, giữ seed tám rule

**Interface:** seed defaults idempotent; old batch operations báo lỗi không ghi điểm.

- [x] Viết failing tests seed→exact8, seed hai lần→không thêm, rule có sẵn không bị overwrite; legacy rescore API/alias không mutation, `prioritize` chỉ sắp xếp score hiện tại.
- [x] Tách `LeadScoringRuleProvisioner.EnsureDefaultRulesAsync(Guid tenantId, CancellationToken ct)` từ batch class, chỉ dùng `LeadScoringDefaults.Rules`; không thêm `sends_dm`. Endpoint seed gọi provisioner; DI đăng ký provisioner thay batch class.
- [x] Retire route `/api/leads/rescore` và handler. Xóa `LeadBatchRescorer` khi không còn caller; route exact đã gỡ; GET404/POST405 qua ASP.NET method matching (ruling §15), không fallback mutation.
- [x] Adapter reject `batch_score`/`rescore`/`score_all` bằng `NotSupportedException` có message “Historical lead rescoring is disabled; scoring follows new inbound messages.”; `prioritize` gọi list sorted score. Sửa InferOperation, error text và tool schema/description không advertise batch. Giữ create/list và event-based score/lifecycle hiện có vì không phải recompute lịch sử.
- [x] Bỏ `batch_score` khỏi instructions default seeder; kiểm tra prompt tenant đã persist có còn hướng dẫn cũ. Chỉ chỉnh nội dung batch default đã nhận diện qua cơ chế config/prompt versioning có sẵn; không overwrite custom tenant prompt hoặc hardcode prompt mới vào worker.
- [x] Cập nhật tests seed count/rescore route/sweep list, comment Program và mọi alias tìm được. Frontend chỉ sửa nếu search thấy call thực tế.

```powershell
rg -n "LeadBatchRescorer|RescoreTenantAsync|batch_score|score_all|/rescore" src tests
dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~LeadsEndpointsTests|FullyQualifiedName~PostValidationSweepTests"
dotnet test tests/Clawbot.Agents.Tests --filter "FullyQualifiedName~LeadRescoreCompatibilityTests"
```

**Gate:** search chỉ còn intentional reject/regression/documentation; seed không đổi score.


**Checkpoint25/11/2026:** T5/T6 DONE local; [LS1114-HANDOFF](LS1114-HANDOFF.md) và EVIDENCE §15 ghi gates/limits. Unique membership được chứng minh bằng constraint rejection; không dựng fixture đa thành viên trái schema. Active drip Chat-off/AI-on có thể gửi qua adapter được thay thế; không thay policy hoặc gửi thật.

### T7 — Nghiệm thu tích hợp, cutover và handoff

**Interface:** release đã kiểm thử → activation một lần + worker hoạt động độc lập; rollback không double-score.

- [ ] Build/test các module đã đổi; ghi full suite failures nếu có, không đổi thành “suite xanh” bằng isolated rerun. SQL/RabbitMQ evidence tách fake/local; không thử SQL mutation vào production để thay test.

```powershell
dotnet build ClawBot.sln
dotnet test tests/Clawbot.Domain.Tests --filter "FullyQualifiedName~Leads"
dotnet test tests/Clawbot.Agents.Tests --filter "FullyQualifiedName~Lead"
dotnet test tests/Clawbot.Infrastructure.Tests --filter "FullyQualifiedName~Lead|FullyQualifiedName~CommittedMessageOutbox"
dotnet test tests/Clawbot.Api.Tests --filter "FullyQualifiedName~Lead|FullyQualifiedName~PancakePolling|FullyQualifiedName~Webhook"
git diff --check
```

- [ ] Nghiệm thu môi trường cô lập: Chat off + new inbound→evaluation/score/audit; hai Sale/hai page; duplicate/restart/broker outage; old timestamp/new ingest, null AcceptedAt, history/reconciliation→không scoring; legitimate retry sau cutover→không mất/không double. Đo p95 commit→terminal <60s ở tải đại diện và ghi cấu hình.
- [ ] Review thay đổi, manifest/binary/schema, outbound configuration và lỗi health production. Còn readiness500 hoặc chưa rõ outbound/privacy thì chưa promote active worker; ghi blocker cụ thể.
- [ ] Backup restore-verified mới. Migration additive với activation off. Deploy passive candidate; smoke không consume/gọi provider. Chuẩn bị rollback binary đã vô hiệu Chat scoring hook.
- [ ] Cutover có kiểm soát: pause producer/ingest ngắn; drain raw queue và outbox cũ bằng release tương thích; xác nhận queue/error backlog không bị gán mới AcceptedAt; set `enabled_at=SYSUTCDATETIME()` cho tenant đích; promote release gỡ hook cũ + consumer mới; resume ingest. Không seed pending từ messages cũ.
- [ ] Smoke bằng tin inbound mới được phép ở test page hoặc quan sát tin thật tiếp theo; không tự gửi tin khách để kiểm thử. Đọc API/SQL/UI theo A/B, ghi MessageId, delta và reason sanitized. Giữ trạng thái Chat off nếu đang off.
- [ ] Theo dõi pending oldest/error/latency/lifecycle notifications. Technical redrive chỉ pending MessageId có source/activation hợp lệ, không xóa terminal receipt.
- [ ] Diễn tập rollback: pause ingest, stop Lead consumer, giữ SQL receipt/outbox và điểm; chuyển rollback binary không hook Chat scoring; resume ingest theo trạng thái đã định. Không set lại activation khi restart, không restore toàn DB để rollback code, không chạy batch bù lịch sử.
- [ ] Cập nhật EVIDENCE/SPEC/audit theo actual results; chỉ đánh implementation done nếu mọi AC đạt. Giữ artifact failure/unrun rõ ràng. Commit/push/release chỉ theo yêu cầu triển khai thực tế của người dùng.

**Gate:** evidence chứng minh outcome đã yêu cầu; không suy independent Lead live từ việc API rule trả200.

## 5. Coverage tự rà soát

| AC | Tasks | Bằng chứng cần |
|---|---|---|
| 01, 02, 11 | T2,T4,T7 | New message scoring với Chat/AI off và Chat gateway lỗi. |
| 03, 04 | T1,T3 | Same-input parity, fast-reply-only, cumulative và stale guard. |
| 05, 06 | T2,T3,T7 | SQL/RabbitMQ thật, concurrency, crash, broker outage. |
| 07 | T0,T2,T7 | Cutoff/provenance, legacy backlog, không seed lịch sử. |
| 08, 09 | T0,T5,T7 | A/B API/UI/notifications, no least-busy reassignment. |
| 10 | T6 | Seed exact8, unsupported batch API/aliases no mutation. |
| 12 | T4,T7 | Passive/Lead-stopped không apply hoặc ACK completed. |

Tiến độ thực thi chuẩn nằm trong TASKS/EVIDENCE: LS-02..15 DONE local; gate2492pass/0fail/2existing skip, latency và OS restart đạt trong profile đã ghi. [LS15-ACCEPTANCE](LS15-ACCEPTANCE.md) phân biệt local/controlled/SQL; [RELEASE-RUNBOOK](RELEASE-RUNBOOK.md) ghi các gate còn mở. LS-16 BLOCKED/PARTIAL, LS-01 VPS/KL-14 live giữ blocker; LS-17 TODO. Dừng tại checkpoint local L-E, chưa release/deploy/activate.
