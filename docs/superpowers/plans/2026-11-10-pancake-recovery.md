# Pancake Recovery Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Khôi phục việc lưu hội thoại Pancake sau sự cố Qdrant, nhập tin tồn mà không gửi phản hồi cũ, rồi loại việc gọi vector khỏi đường ghi tin.

**Architecture:** Giữ polling, SQL Server, RabbitMQ/MassTransit và Qdrant hiện có. Đợt A bổ sung chốt phục hồi nhỏ, nâng giới hạn file của riêng Qdrant và xử lý backlog có kiểm soát. Đợt B ghi yêu cầu đồng bộ contact cùng transaction SQL/outbox, xử lý vector bằng consumer riêng có timeout.

**Tech Stack:** .NET 8, EF Core 8, MassTransit, RabbitMQ, SQL Server 2022, Qdrant, Docker Compose, React/SignalR.

**Spec:** Phần “Thiết kế và phạm vi” trong tài liệu này; tham chiếu `.sdd/specs/17-webhook-realtime-inbox/PLAN.md` cho hướng tích hợp sau này.

**Status:** `DRAFT / PLANNING ONLY` — chưa sửa runtime code, build release, restart, ghi database hoặc triển khai theo kế hoạch này. Lựa chọn dưới đây là đề xuất của người lập kế hoạch, chưa phải phê duyệt triển khai.

## Global Constraints

- Giữ nguyên dirty worktree. Khi được yêu cầu thực thi, tạo checkout/worktree riêng từ nền production đã đối chiếu; không đóng gói toàn bộ root `main`.
- Giữ một API instance phục vụ SignalR và Redis Pub/Sub bridge hiện có. Không thêm Redis Backplane, Redis Streams, broker, thư viện hoặc thay transport.
- Giữ khóa mã hóa, TLS, page tokens, SQL/RabbitMQ credentials và volume hiện tại. Không ghi chúng vào tài liệu, terminal output hoặc Git.
- Giữ cron KB `*/30 * * * *` và các patch production đã xác minh. Không tự triển khai SPEC-17/18/19 hoặc đổi polling sang webhook trong incident này.
- Không purge/delete queue, xóa `processed_messages`, xóa collection, rebuild database, chạy migration tự động hoặc resend tin có kết quả chưa xác định.
- Khôi phục giới hạn file cần **recreate riêng container Qdrant**; `docker restart` không cập nhật `HostConfig.Ulimits`.
- Schema hiện có là nguồn sự thật. Đợt A/B dự kiến không cần DDL; dùng các bảng outbox đã có, phải kiểm tra mapping/migration thực tế trước thực thi.
- Đây là kế hoạch. Mọi lệnh làm thay đổi production bên dưới chỉ chạy trong phiên thực thi được người dùng yêu cầu.

## Review Focus

1. Comment job, resumer, debounce và tin Sale gửi tay đều có thể đi vòng qua Chat Agent toggle: phải chứng minh không có provider POST trong recovery.
2. Cutoff phải còn hiệu lực sau khi mở lại, kể cả job cũ/retry và hội thoại mới tạo trong lúc drain; không chỉ tắt cờ trên 523 hội thoại hiện có.
3. Contact commit và vector request phải cùng transaction/scoped DbContext; crash hoặc broker outage không được để contact mất yêu cầu sync.
4. Một tin queue ACK hoặc `MAX(sent_at)` tăng không chứng minh UI đúng, không trùng, đúng tenant hoặc đầy đủ lịch sử.
5. Rollback ứng dụng sau khi ACK backlog không được restore SQL riêng lẻ về trước drain và không được khởi động binary cũ bỏ qua recovery guard.

## Bằng chứng và giới hạn chẩn đoán

Quan sát trực tiếp VPS ngày 10/11/2026; số queue thay đổi theo thời gian, cần chụp lại khi bắt đầu:

| Hạng mục | Bằng chứng |
| --- | --- |
| Release | `/etc/clawbot/releases/kb30m-20261105` |
| Source commit trong metadata release | `e3fbc015cbab6c7b994d4a23c6f80232a8b1320c` |
| Patch Infrastructure của KB 30 phút | SHA256 `cac120c36453607f6fbc783138f710266622e4dacda25dd5772aef4c2c24fead` |
| API image | `sha256:7a3c81b2cacef5060161c27a3f82cc6eff9ee49f4781e11ab7eba9adc128bc4d` |
| AgentService image | `sha256:e59f9407322086bdecbe1f7f6dabfed7e37ad19a35b9ed0a2b1883d94f029175` |
| Qdrant image | `sha256:419d72603f5346ee22ffc4606bdb7beb52fcb63077766fab678e6622ba247366` |
| Qdrant FD | 1.024 đang mở / soft 1.024 / hard 524.288; Compose chưa cấu hình ulimits |
| Phân loại FD | 911 storage files, 30 sockets, còn lại pipe/anon/khác; không đủ cơ sở kết luận socket leak |
| Qdrant log | `Too many open files (os error 24)` khi accept connection và flush segment/payload index |
| Kết nối Qdrant | API → Qdrant, host → Qdrant và loopback trong Qdrant đều timeout |
| SQL messages | 11.837; mới nhất `2026-11-05T08:07:13.312Z` = 15:07:13 Việt Nam |
| SQL conversations | 523; cả 523 đang open và bật AI ở lần kiểm tra 07:37 UTC |
| Poll markers, 08:46 UTC | 58.982; mới nhất `2026-11-10T08:46:02.205Z` |
| Queue, khoảng 08:46 UTC | `ChannelInboundMessage`: ready 47.143, unacked 2, consumers 2 |
| Outbox lúc 07:36 UTC | OutboxMessage/OutboxState đều rỗng; backlog nằm ở broker |
| Tài nguyên host | RAM còn khoảng 14 GB available, đĩa còn khoảng 196 GB; chưa thấy OOM/restart loop |

Chuỗi lỗi được chứng cứ hỗ trợ: Qdrant hết FD → vector calls không hoàn tất → consumer chưa ACK → broker tích tin → SQL/UI dừng. Code `ChannelMessageIngestor.UpsertContactAsync` gọi embedding/vector trước SaveChanges khi tạo contact; `ConcurrentMessageLimit=1` trên mỗi consumer làm hai consumer cùng kẹt trở thành điểm chặn chung.

Chưa đo stack của hai consumer nên chưa xác nhận chính xác RPC chúng đang chờ. Có thêm Hangfire application-lock wait chain `66 → 88 → các session khác`; chưa chứng minh liên quan nhân quả với Qdrant. Không kill SQL session hoặc quy mọi lỗi nền cho một nguyên nhân. Chưa xác nhận tính đầy đủ dữ liệu Pancake cho từng page, độ bền trên sự cố broker, hay kiểm tra UI có đăng nhập.

## Thiết kế và phạm vi

### Các hướng đã cân nhắc

| Hướng | Đổi lại | Quyết định đề xuất |
| --- | --- | --- |
| Chỉ nâng nofile/recreate Qdrant | Ít thao tác nhưng ngay khi consumer hồi phục, backlog có thể kích hoạt AI/comment/drip | Không dùng trước khi có chốt gửi được kiểm chứng |
| Chốt recovery nhỏ → phục hồi hạ tầng → vector consumer riêng | Có một patch ứng dụng trước thao tác Qdrant; giữ được kiểm soát gửi và tận dụng outbox/broker | Chọn hướng này |
| Triển khai toàn bộ SPEC-17 để thay polling | Bao trùm history/eligibility nhưng kéo thêm schema, webhook và nhiều thay đổi ngoài incident | Để phase riêng |

### A. Chốt recovery và cutoff

Tạo options nhỏ trong Infrastructure, bind một lần tại shared DI, áp dụng cho cả API và AgentService:

```csharp
public sealed class InboxRecoveryOptions
{
    public const string SectionName = "InboxRecovery";
    public bool Enabled { get; init; }
    public DateTimeOffset? AutomationNotBeforeUtc { get; init; }
}
```

- `Enabled=true`: consumer vẫn ingest/ACK nhưng không schedule AI; resumer, entrypoint ChatAgent gRPC và comment job thoát trước LLM/claim/send. Drip job không tiến enrollment hoặc tạo retry trong recovery. `PancakeChannelAdapter.SendPayloadAsync` từ chối trước network với mã `inbox_recovery_active`, kể cả tin Sale gửi tay. Người vận hành thông báo cửa sổ tạm ngừng gửi; không đổi âm thầm các cờ AI của hội thoại.
- Chặn tại adapter là lớp cuối cho các caller khác/schedule cũ. Đây là chốt **các send qua Pancake**, không tuyên bố bao phủ mọi publisher Meta/TikTok bên ngoài đường này.
- `AutomationNotBeforeUtc=T_live`: sau recovery chỉ inbound có **timestamp gốc của provider** `> T_live` được tự kích AI/comment. Giữ giá trị trong release environment qua restart. Ranh giới bằng cutoff bị chặn. Không lấy thời điểm worker retry hoặc thời điểm tạo reply làm thay thế timestamp inbound.
- Producer hiện có `InsertedAt ?? conversation.UpdatedAt ?? UtcNow`, nên `ChannelMessage.SentAt` non-null **không chứng minh** có timestamp gốc. Patch polling và cả hai nhánh parse webhook Pancake: chỉ khi timestamp message gốc hợp lệ mới gắn metadata nội bộ `provider_sent_at` ở dạng ISO UTC. Không tạo key từ timestamp conversation/UtcNow; không copy key tùy ý từ nội dung khách. Vẫn giữ fallback SentAt cho hiển thị/lưu lịch sử, nhưng không dùng fallback đó cho automation.
- Lưu riêng key allowlist `provider_sent_at` vào cột SQL `messages.metadata_json` đã tồn tại: map EF shadow string `MetadataJson` trong MessageConfiguration, đọc bằng `EF.Property<string>(message, "MetadataJson")`, ghi qua Entry.Property cùng SaveChanges. Không serialize toàn bộ metadata chứa PII, không overwrite JSON cũ nếu có. Dùng helper nhỏ trong `Messaging/InboxRecoveryOptions.cs` để đọc timestamp hợp lệ; không cần entity/schema mới. Test real SQL bảo đảm column hiện có đúng type/mapping.
- Tin queue legacy/SQL cũ không có bằng chứng timestamp nguồn: lưu/ACK bình thường, giữ auto fail-closed khi cutoff đã cấu hình. Không tự backfill `provider_sent_at` từ SentAt; reconciliation provider theo external ID là cách xác minh riêng khi cần.
- Resumer tải thêm ID, SentAt và provider timestamp: nếu không có inbound nguồn mới sau cutoff thì không generate; nếu khối cuối trộn tin cũ/mới, userText chỉ ghép tin mới đủ điều kiện, phần cũ chỉ làm history. Giữ lọc blocked/pending approval/handover hiện có.
- Job drip có `NextSendAt <= cutoff` không được tự gửi bù sau khi mở lại: lọc khỏi query lấy due enrollments **trước Take(50)**, giữ nguyên trạng thái/CurrentStep/NextSendAt và xuất inventory ID để người vận hành xử lý riêng. Không đánh dấu sent, tự dời thời điểm hoặc để 50 lịch cũ chiếm đầu batch và làm đói lịch mới. Không thêm status/schema chỉ để hold lần này.
- ChatAgent gRPC kiểm tra recovery trước generate/send. Thêm field additive `string trigger_message_id = 5` vào `proto/agent_chat.proto`; resumer truyền ID inbound mới nhất đủ điều kiện qua gateway. Khi cutoff có giá trị và request có conversation, server phải tải đúng trigger ID thuộc tenant+conversation, direction inbound, có provider timestamp sau cutoff; thiếu/sai/cũ thì blocked trước LLM. Không dùng một inbound mới khác trong hội thoại để hợp thức hóa intent cũ. Legacy caller không gửi field vẫn deserialize được nhưng bị hold sau incident; sandbox không có conversation không được phát channel send.
- Không enqueue tự động resend khi gate mở. Những outbound có `pending_send`/`send_failed`/kết quả mơ hồ trước incident phải phân loại riêng; không đổi hàng loạt thành “chưa gửi”.
- Timestamp queue legacy và cutoff chỉ là biện pháp incident. Định danh Source/AcceptedAt và `automation_eligible` bền vững của SPEC-17 là hướng hợp nhất sau này; không tạo bộ field cạnh tranh hoặc nhận rằng cutoff giải quyết mọi history sync.
- `Enabled=false`, cutoff null giữ hành vi cũ cho môi trường bình thường. Cấu hình sai timestamp phải fail startup; không tự bỏ cutoff. Tại production sau incident không để cutoff null.

### B. Giới hạn Qdrant bền vững

Đặt trong Compose production chuẩn và release override thực sự được dùng:

```yaml
services:
  qdrant:
    ulimits:
      nofile:
        soft: 65536
        hard: 524288
```

Giữ nguyên image, volume `clawbot-production_qdrant_data`, network và collection. 65.536 là mức khởi đầu đề xuất có dư địa so với 1.024, không phải chứng minh Qdrant hết tăng FD. Cảnh báo FD/soft ≥70%, dừng mở tải mới nếu ≥85% hoặc có EMFILE. Đo xu hướng 24 giờ; chỉ nghiên cứu version/segment/index tuning nếu tiếp tục tăng bất thường.

Wrapper hiện tại `/usr/local/bin/clawbot` nạp đúng hai file từ symlink `current`: `docker-compose.production.yml` và `migration.override.yml`, cùng `effective.env`. Thêm một YAML thứ ba mà wrapper không nạp sẽ không bền vững. Tạo release mới, giữ hai file và cập nhật phần qdrant trong override; không sửa trực tiếp release hiện hành. `sudo -n` đã xác minh hoạt động.

### C. Tách vector khỏi ghi tin

Luồng đích:

```text
Pancake → polling → ChannelInboundMessage
                         ↓
                 contact + message + vector request
                   cùng SQL transaction/outbox
                         ↓ commit / ACK
                   SQL → API / UI

outbox → ContactVectorSync → embedding → Qdrant
             timeout/retry riêng, không chặn inbox
```

- Contract mới `ContactVectorSyncRequested(Guid TenantId, Guid ContactId)` trong SharedKernel/Vectors; chỉ gửi ID, không gửi tên/điện thoại/email/vector vào broker.
- `ChannelMessageIngestor` bỏ gọi trực tiếp `_embeddingSync.UpsertContactAsync`; publish request cho contact mới trong **cùng scope/DbContext và transaction** với contact commit. Giữ public `IngestAsync` và `IngestResult` hiện có.
- Với inbound consumer, dùng EF consumer outbox trên endpoint cùng `AppDbContext`; với HTTP/direct ingestion, dùng bus outbox cùng request scope. Không tái dùng cách tạo `CreateScope()` bên trong `DomainEventDispatchInterceptor`: scope khác chưa chứng minh cùng transaction, dù comment nói atomic. Không mở rộng incident thành refactor interceptor chung.
- Consumer vector queue riêng `ContactVectorSync`, concurrency/prefetch 1 mỗi host. Tải contact đúng tenant, bỏ qua contact không còn tồn tại/đã xóa; upsert theo Contact.Id, collection dimension hiện hành, idempotent khi redelivery. Tải lại trạng thái hiện tại mỗi lần retry.
- Giữ `IContactEmbeddingSync.UpsertContactAsync` và `BackfillAllAsync` cho consumer/backfill. Không làm backfill toàn bộ contact trong lúc drain inbox. Không thêm tự động sync mọi lần đổi contact vì hiện đường này chỉ sync lúc tạo.
- Worker giới hạn tổng embedding+vector 30 giây. Mỗi public operation của `QdrantVectorStore` có deadline tổng 10 giây, bao gồm EnsureCollection và RPC chính, dùng linked CancellationToken; cancellation của host được truyền nguyên. Cấu hình `Vector:Qdrant:RequestTimeoutSeconds=10`, validate 1..60 giây.
- Retry vector theo 5/30/120 giây trên queue riêng; lỗi cuối vào `ContactVectorSync_error`, có số đếm/cảnh báo và quy trình replay theo ID sau sửa. Không nuốt lỗi rồi ACK thành công. Dùng message retry sẵn có, không thêm delayed-exchange plugin.
- Existing outbox có thể chuyển tiếp nhiều lần, nên bảo đảm **at-least-once + idempotent**, không mô tả exactly-once ở broker. Kiểm tra real SQL/RabbitMQ cho cả consume scope và HTTP scope trước khi kết luận atomic.

## Runbook phục hồi production — sau khi patch A đã được kiểm tra

### A0. Chuẩn bị, cô lập và backup

- [ ] Chụp release/image IDs, hash metadata, queue ready/unacked/error, message inbound mới nhất theo từng inbox, cron và FD trước thao tác. Lưu artifact đã sanitize cùng thời gian UTC/VN.
- [ ] Tạo checkout riêng từ commit production; tái tạo patch KB 30 phút theo `kb-schedule-metadata.json`, đối chiếu hash assembly/baseline. Nếu không tái tạo được nền thì dừng build candidate, không lấy dirty root thay thế.
- [ ] Build API **và** AgentService cho patch A; cả hai đều dùng shared Infrastructure/consumer. Test gate cho mọi đường §A, rồi smoke candidate passive trong môi trường tách biệt, không kết nối consumer/provider production.
- [ ] Tạo release mới dưới `/etc/clawbot/releases/`, giữ owner/mode bảo vệ của env, TLS/keys/image pins và project name `clawbot-production`. Dùng explicit candidate paths trước promote; `sudo clawbot` vẫn trỏ release cũ cho tới lúc đổi symlink.
- [ ] Trước khôi phục Qdrant, dừng có kiểm soát **cả API và AgentService** để chặn consumer/job chưa có guard và lời gọi đang chạy. Kiểm tra không còn consumer của các host này, 2 tin unacked được broker requeue. Không đóng broker connection bằng lệnh force trước graceful stop.
- [ ] Khi ứng dụng quiescent, backup SQL và `RESTORE VERIFYONLY`; dừng Qdrant, tạo bản sao offline volume Qdrant có checksum, xác minh dung lượng/quyền trước copy. Không gọi RabbitMQ export definitions là backup messages; broker/volume queue được giữ nguyên và không restart trong đợt này.

### A1. Recreate riêng Qdrant

- [ ] Kiểm tra `compose config` bằng parser/allowlist, chỉ xuất image/volume/ulimit cần thiết; không in environment đã render. Xác nhận project/volume cùng tên trước và sau.
- [ ] Với Compose của **candidate release** chạy `up -d --no-deps --force-recreate qdrant`. Không chạy `up` toàn stack, `down`, `down -v`, pull image mới hoặc prune volume.
- [ ] Xác minh `HostConfig.Ulimits` và `/proc/<qdrant-pid>/limits` đều soft 65.536/hard 524.288; không chỉ đọc limit của shell PID 1.
- [ ] Kiểm tra loopback `/healthz`, API-network HTTP 6333, client gRPC 6334 và một query đọc trên collection hiện có. Mỗi probe ≤5 giây; ít nhất ba lần liên tiếp tốt. So sánh collection/point counts với baseline; xem log recovery/flush/EMFILE. Không rebuild/xóa collection khi lỗi mở lại dữ liệu.
- [ ] Không khởi động consumer nếu volume identity sai, point counts bất thường hoặc Qdrant chưa stable. Lưu hiện trạng, giữ app dừng và đi nhánh rollback.

### A2. Khôi phục consumer và drain

- [ ] Khởi động API/AgentService bằng image patch A, `InboxRecovery__Enabled=true` trên **cả hai**; ban đầu API `passive`, AgentService `active` để chỉ một consumer chạy pilot và chưa có polling/Hangfire từ API. Xác minh guard đã nạp và không có provider POST trong test/pilot.
- [ ] Pilot tối đa 5 phút: broker ACK tăng, inbound SQL tăng hoặc có dedup hợp lệ được giải thích, error queue không tăng, Qdrant ổn. Nếu không ACK tiến triển trong 2 phút khi queue có tin thì giữ guard, kiểm tra lỗi và restart chỉ host giữ unacked; không restart toàn stack hoặc kill SQL lock tùy tiện.
- [ ] Sau pilot, cho API `active` với guard vẫn true để polling tiếp tục lấy tin và có lại hai consumer. Không để tắt polling hàng giờ: endpoint hiện chỉ lấy tối đa 50 conversations/50 messages nên có nguy cơ hụt lịch sử khi ngừng quá lâu.
- [ ] Mỗi 60 giây ghi ready+unacked, ACK/redelivery/error, outbox, số inbound SQL và mới nhất theo inbox, FD, health, SQL lock waits. Tốc độ drain thực = mức giảm queue / thời gian khi polling đang chạy. Chỉ ước lượng ETA sau 5–10 phút đo; không lấy số lượng tin chia cho throughput giả định.
- [ ] Nếu queue tăng liên tục hoặc không giảm trong 5 phút, điều tra publish rate/consumer failures/Qdrant/SQL. Không tự tăng concurrency hoặc bỏ dedup để ép tốc độ. Nếu throughput thấp vì vector, có thể thực hiện B trước khi drain xong, nhưng giữ nguyên guard/cutoff và qua đầy đủ gate B.

### A3. Xác minh dữ liệu/UI và mở lại gửi

- [ ] Chứng minh queue tồn được xử lý bằng ACK/dedup/error inventory, không chỉ thấy count giảm. Error queue phải không có tin chưa giải thích. Với live traffic, chấp nhận queue gần 0 và tuổi tin dưới ngưỡng; không bắt chờ 0 tuyệt đối vô hạn.
- [ ] Theo dõi ít nhất 3 mẫu cách nhau 60 giây: không giữ nguyên một unacked vô tiến triển, backlog cũ không còn, outbox không già hóa. Lưu max **inbound external message** theo từng inbox; không dùng reply generated/blocked mới tạo để giả lập freshness.
- [ ] Đối chiếu read-only Pancake cho 11 inbox đã nối: timestamp và external ID của mẫu mới, mẫu sau 5/11, tin giữa khoảng gián đoạn, owner echo và group. Kiểm tra tenant/inbox đúng, dedup unique. Không lấy một page API để tuyên bố đủ lịch sử.
- [ ] Nếu phát hiện khoảng hụt do giới hạn polling 50, ghi rõ page/thread/time range, số lượng biết được và phần UNKNOWN. Lập backfill có pagination/checkpoint và không automation theo WH-08 của SPEC-17 như child riêng trước khi cam kết đầy đủ dữ liệu; không reset `processed_messages` để thử lấy lại.
- [ ] Mở UI bằng tài khoản có quyền đúng page: kiểm tra hội thoại sau 5/11, chi tiết tin, lọc theo inbox, refresh/reconnect và không trùng. Test tự động fixture và kiểm tra UI production được ghi riêng. Không tự gửi tin cho khách; dùng inbound tự nhiên hoặc tester được chỉ định gửi từ tài khoản test.
- [ ] Trước mở AI, chốt `T_live` UTC tại thời điểm kết thúc kiểm tra, persist `InboxRecovery__AutomationNotBeforeUtc` trên cả hai host, rà lịch drip/due jobs và outbound trạng thái chưa xác định. Giữ guard true trong lúc cập nhật cutoff và restart host cần thiết; verify cả hai nhận cùng cutoff.
- [ ] Khi tất cả kiểm tra gửi an toàn đạt, đổi `Enabled=false` và giữ cutoff. Kiểm tra tin cũ/retry không gửi; chỉ inbound test mới hơn cutoff có thể kích AI đúng handover/review. Tiếp tục theo dõi 30 phút và FD 24 giờ. Mở lại provider send là bước vận hành riêng trong phiên thực thi, không được suy ra từ việc tăng nofile thành công.

## Implementation tasks

### Task 1 — Recovery guard và ngăn gửi bù tin cũ

**Files:**
- Create: `src/shared/Clawbot.Infrastructure/Messaging/InboxRecoveryOptions.cs`.
- Modify: `Messaging/ChannelInboundMessageConsumer.cs`, `Messaging/AiAutoReplyResumer.cs`, `Jobs/CommentAutoReplyJob.cs`, `Jobs/DripSequenceJob.cs`, `Channels/Pancake/PancakeChannelAdapter.cs`, `DependencyInjection.cs` trong cùng Infrastructure root.
- Modify: `src/api/Clawbot.Api/Services/PancakePollingService.cs`, `src/shared/Clawbot.Infrastructure/Channels/ChannelMessageIngestor.cs`, `src/shared/Clawbot.Infrastructure/Persistence/Configurations/DomainModelConfigurations.cs` cho provenance timestamp bền vững trên column đã có.
- Modify: `proto/agent_chat.proto`, `src/shared/Clawbot.Infrastructure/Messaging/GrpcChatAutoReplyGateway.cs` cho trigger ID; rebuild generated contracts theo build project, không sửa generated files tay.
- Modify: `src/agents/Clawbot.AgentService/Services/ChatAgentGrpcService.cs` để chặn entrypoint đi vòng resumer; create tests `tests/Clawbot.Agents.Tests/Services/ChatRecoveryGateTests.cs`.
- Modify tests: `tests/Clawbot.Infrastructure.Tests/PancakeChannelAdapterTests.cs`, `AiAutoReplyTrailingBlockTests.cs` và fixture callers bị đổi constructor.
- Create tests: `tests/Clawbot.Infrastructure.Tests/Messaging/InboxRecoveryTests.cs`.

**Interfaces:** Options/metadata/proto §A; giữ nguyên adapter send methods. Đổi gateway thành `Task ReplyAsync(Guid tenantId, Guid conversationId, string userText, IReadOnlyList<string> history, Guid? triggerMessageId, CancellationToken ct)` và cập nhật mọi caller/mock trong cùng task. Thêm optional `Guid? MessageId = null, DateTimeOffset? ProviderSentAt = null` vào cuối internal `ReplyContextMessage`; giữ các test constructors cũ hợp lệ khi cutoff null. Nếu cutoff có giá trị mà thiếu timestamp nguồn thì fail closed, không đổi null thành UtcNow.

- [ ] Viết test fail: recovery vẫn lưu inbound nhưng không debounce/LLM/comment/drip/send; tất cả ba action `reply_inbox`, `reply_comment`, `private_replies` gọi HTTP đúng **0 lần**, kể cả manual send và job đã queued.
- [ ] Viết test fail: sau mở lại, provider timestamp `<` hoặc `==` cutoff không kích auto; timestamp nguồn `>` cutoff có thể kích khi guard/handover/review cho phép. Missing timestamp dù fallback SentAt = UtcNow > cutoff vẫn bị chặn; queue legacy thiếu key và JSON cũ/malformed không được tự nâng thành live. Mixed block không đưa tin cũ vào userText; restart giữ cutoff; tenant không bị trộn; gate không tiến drip enrollment hoặc tạo resend intent. Có hơn 50 drip cũ vẫn xử lý được drip mới đủ điều kiện mà không gửi lịch cũ. Direct gRPC thiếu/sai/cross-tenant/cũ trigger ID bị blocked, kể cả khi hội thoại có inbound mới khác.
- [ ] Thêm real SQL test lưu/đọc provider timestamp qua metadata_json cùng message; source polling/webhook parse test chỉ gắn key từ timestamp message gốc hợp lệ. Proto compatibility test legacy request thiếu field vẫn deserialize, server fail-closed với cutoff; request mới đi hết gateway/server giữ nguyên trigger ID.
- [ ] Chạy test để thấy fail trước patch, sau đó implement đúng §A. Snapshot các cờ hội thoại phải không bị đổi bởi recovery flag.
- [ ] Chạy focused tests và kiểm tra mọi caller/constructor; kiểm chứng provider POST bằng fake transport/harness, không gọi provider thật.
- [ ] Ghi diff/review và artifact. Chỉ commit khi người dùng yêu cầu; không push/deploy chỉ vì task test pass.

### Task 2 — Compose nofile và runbook có thể vận hành

**Files:** Modify `deploy/docker-compose.production.yml`, `deploy/production/README.md`, `deploy/ci/verify-production-deployment.ps1`; create `deploy/production/pancake-recovery.md` từ runbook A0–A3 khi triển khai. Release files trên VPS được tạo riêng trong phiên triển khai, không commit protected env.

**Interfaces:** `services.qdrant.ulimits.nofile` theo §B; wrapper vẫn dùng hai file release hiện có. Không thay Qdrant image/digest hoặc global Docker daemon limits.

- [ ] Thêm static contract test fail khi Qdrant thiếu/sai soft 65536/hard 524288; kiểm tra không áp limit lên tất cả service và không đổi volume/image.
- [ ] Thêm Compose config và hướng dẫn candidate/recreate/rollback. Validate bằng `powershell -File deploy/ci/verify-production-deployment.ps1`; inspect config qua output đã sanitize.
- [ ] Trong fixture Compose tách biệt, recreate Qdrant và chứng minh actual process limit nhận đúng, health/gRPC tốt, collection còn sau recreate. Không dùng volume production cho test.
- [ ] Chỉ sau Task 1 + Task 2 đạt mới thực thi runbook A0–A3 khi được yêu cầu. Thu thập evidence mỗi bước; chưa mở AI nếu chưa chốt cutoff và audit scheduled send.

### Task 3 — Durable contact vector request và consumer riêng

**Files:**
- Create: `src/shared/Clawbot.SharedKernel/Vectors/ContactVectorSyncRequested.cs`.
- Create: `src/shared/Clawbot.Infrastructure/Messaging/ContactVectorSyncConsumer.cs`, chứa consumer và definition theo pattern hiện tại.
- Modify: `src/shared/Clawbot.Infrastructure/Channels/ChannelMessageIngestor.cs`, `Messaging/ChannelInboundMessageConsumer.cs`, `DependencyInjection.cs`.
- Create tests: `tests/Clawbot.Infrastructure.Tests/ContactVectorOutboxSqlServerTests.cs`, `Messaging/ContactVectorSyncConsumerTests.cs`.

**Interfaces:** Record §C. Consumer `Task Consume(ConsumeContext<ContactVectorSyncRequested> context)` tái dùng `IContactEmbeddingSync.UpsertContactAsync(Contact contact, Guid tenantId, CancellationToken ct)`; ingestor nhận scoped `IPublishEndpoint` thay dependency gọi vector trực tiếp. Register consumer trên shared DI cho API/AgentService với queue name cố định `ContactVectorSync`.

- [ ] Viết regression fail: Qdrant không đáp ứng mà ingest contact mới vẫn commit message/contact và request durable; không gọi vector trên đường ingest.
- [ ] Viết real SQL/outbox test cho cả HTTP scope và inbound consume scope: rollback business write không để lọt request; commit rồi crash trước broker delivery vẫn có request; broker unavailable không làm mất request; outbox delivery/redelivery cuối cùng đưa đúng Contact.Id lên vector.
- [ ] Implement scoped publish + EF consumer outbox theo §C; không dùng scope mới trong interceptor. Kiểm tra transaction thật bằng integration, không tin comment hoặc mock IPublishEndpoint để kết luận atomic.
- [ ] Consumer tải contact theo tenant, không embed deleted/missing/wrong-tenant, idempotent cùng point ID, đọc state mới khi retry. Test hai yêu cầu cùng contact không tạo hai point; hai tenant không đọc dữ liệu nhau.
- [ ] Chạy tests real SQL/RabbitMQ bằng disposable runtime; giữ guard Task 1. Không thêm schema hoặc dependency nếu chưa có yêu cầu được chứng minh.

### Task 4 — Deadline, retry và khả năng quan sát vector

**Files:** Modify `src/shared/Clawbot.Infrastructure/Vectors/QdrantOptions.cs`, `QdrantVectorStore.cs`, `Messaging/ContactVectorSyncConsumer.cs`; create tests `tests/Clawbot.Infrastructure.Tests/Vectors/QdrantDeadlineTests.cs`; bổ sung runtime config mẫu không có secret nếu cần.

**Interfaces:** Thêm `QdrantOptions.RequestTimeoutSeconds` default 10, validation 1..60. Giữ `IVectorStore` và `IContactEmbeddingSync` public interfaces; worker tổng 30 giây và retry 5/30/120 giây theo §C.

- [ ] Test fail bằng transport/server cố tình không trả lời: mỗi vector public operation kết thúc trong configured budget, bao gồm EnsureCollection + operation; caller cancellation ngắt ngay, không bị đổi thành success.
- [ ] Test worker hết tổng 30 giây, throw để retry và cuối cùng error queue; inbox consumer vẫn ACK tiến triển khi vector queue thất bại. Test phục hồi Qdrant rồi replay request thành công.
- [ ] Implement deadlines/retry, không Task.Run/fire-and-forget và không nuốt exception trong worker. Log chỉ request/contact/tenant IDs, duration/error kind; không log contact payload/token.
- [ ] Xuất health/FD/vector backlog/error count qua cơ chế vận hành hiện có; chưa cần dashboard mới. Thử Qdrant unreachable trong fixture và chứng minh SQL/UI nhập tin vẫn chạy.

### Task 5 — Rollout B và kiểm tra cuối

**Files:** Cập nhật runbook/evidence/manifest của các task trước; không thêm framework triển khai mới.

**Consumes:** Task 1–4, release baseline đã tái tạo, artifact A, cùng guard/cutoff. **Produces:** release API/AgentService cùng phiên bản và báo cáo trạng thái SQL/UI/vector tách riêng.

- [ ] Build/review API và AgentService đồng bộ; kiểm tra passive không consume cả queue vector mới. Chứng minh message cũ `ChannelInboundMessageReceived` vẫn deserialize được vì contract inbound không đổi.
- [ ] Deploy theo lifecycle production có backup, protected runtime và candidate verification; giữ guard trong cửa sổ thay host. Không kéo các patch root ngoài danh sách; giữ KB cron, TLS và elevated nofile.
- [ ] Kiểm tra dữ liệu sau 5/11, tenant/inbox/dedup, backlog inbound, backlog vector, error queues, HTTP/gRPC health và UI reconnect. Vector degraded và inbox recovered phải được báo riêng, không gộp thành “100% xong”.
- [ ] Fault drill fixture: tắt Qdrant 2 phút, nạp inbound mới, thấy SQL/UI lưu; khôi phục Qdrant, vector catch up. Không gây fault drill trên production đang phục hồi.
- [ ] Bàn giao release IDs, backup IDs, startup modes, recovery flag/cutoff, actual FD limits, queue metrics, coverage còn thiếu và thao tác rollback đã kiểm tra. Theo dõi 24 giờ không EMFILE và không queue già hóa.

## Kiểm tra và tiêu chí nghiệm thu

- Focused: `dotnet test tests/Clawbot.Infrastructure.Tests/Clawbot.Infrastructure.Tests.csproj --filter "FullyQualifiedName~InboxRecovery|FullyQualifiedName~PancakeChannelAdapter|FullyQualifiedName~AiAutoReplyTrailingBlock|FullyQualifiedName~ContactVector|FullyQualifiedName~QdrantDeadline"`.
- Chat entrypoint: `dotnet test tests/Clawbot.Agents.Tests/Clawbot.Agents.Tests.csproj --filter "FullyQualifiedName~ChatRecoveryGate"`.
- Config: `powershell -File deploy/ci/verify-production-deployment.ps1`; test Compose fixture chỉ dùng disposable volumes.
- Broader checks tại execution: build solution, tests callers/DI/AgentService chat và Infrastructure suites bị ảnh hưởng; API integration chỉ chạy với SQL/Hangfire fixture đúng cấu hình. Lần thử trước trên snapshot đã build nhưng test discovery mở `clawbot_test` và bị chặn; không ghi là test đã pass, không boot/migrate database người dùng để vượt qua.
- Runtime A: Qdrant effective limits đúng; HTTP/gRPC không timeout; không EMFILE trong 30 phút; queue cũ được ACK/dedup hoặc lỗi có inventory; inbound SQL mới sau 5/11 theo đúng inbox; UI có authenticated proof; recovery không phát provider POST.
- Runtime B: Qdrant down vẫn lưu tin; durable vector requests không mất khi crash/broker outage; upsert lại không trùng; vector backlog có thể phục hồi. History coverage UNKNOWN phải nêu riêng, không dùng queue empty để che phần chưa đối chiếu.
- Canary mở AI: chỉ inbound mới hơn T_live và đủ điều kiện handover/review mới kích auto; old queued comment/resumer/drip không tự gửi bù. Không gửi tin ngoài phạm vi tester đã được chỉ định.

## Rollback và điều kiện dừng

- Qdrant không mở lại storage/health sau recreate: giữ API/AgentService dừng, không purge. Đối chiếu cùng image/mount và quyền trước; chỉ dùng offline snapshot để sửa vector khi có quy trình đã kiểm chứng. SQL là nguồn để tái lập index, không xóa collection để thử.
- Consumer không ACK dù Qdrant đã tốt: giữ guard, lấy lỗi/SQL lock chain mới, restart từng host giữ unacked để broker requeue; không kill SQL session 66 chỉ vì thấy application lock.
- Nếu phát hiện provider POST ngoài dự kiến, dừng cả hai app host ngay trong runbook thực thi, giữ broker/SQL/Qdrant, chụp outbound state và đối soát; không tự resend.
- Rollback app bằng bản **có recovery guard tương thích**, giữ elevated nofile, runtime flag/cutoff và mọi SQL/broker write đã commit. Nếu chỉ có binary cũ không có guard thì dừng xử lý thay vì chạy active để “rollback nhanh”.
- Sau khi backlog đã ACK, không restore SQL riêng về pre-drain: broker đã bỏ các tin ACK. Muốn phục hồi toàn hệ thống theo thời điểm cần backup phối hợp SQL/broker và reconciliation riêng; ngoài thao tác rollback ứng dụng thường.
- Đợt B đã phát vector requests: rollback không được làm mất queue/request. Giữ consumer tương thích hoặc để queue durable chờ forward fix; không xóa queue “không còn dùng”.

## Ranh giới bàn giao

Ưu tiên thực thi: **Task 1–2 + A0–A3**, sau đó **Task 3–5**; có thể đưa B sớm hơn trong drain nếu đo được vector làm throughput không đủ và vẫn giữ guard. Thời gian drain chỉ ước lượng sau đo throughput thực. Kế hoạch không bao gồm triển khai full webhook, nâng version Qdrant, cải tổ Hangfire lock hoặc cam kết đầy đủ lịch sử chưa đối chiếu.

Tài liệu này hoàn tất phần phân tích/lập kế hoạch; thực thi production và mở lại gửi cần một yêu cầu tiếp theo của người dùng. Không có commit/push hoặc cập nhật memory trong phiên lập kế hoạch.
