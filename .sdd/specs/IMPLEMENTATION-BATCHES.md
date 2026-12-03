# Kế hoạch chung — Self-learning trước, Lead độc lập, Pancake Webhook

**Ngày:** 2026-11-05. **Ưu tiên người dùng chốt:** Self-learning → Lead độc lập → Webhook/Inbox. **Trạng thái:** chỉ kế hoạch/workspace, chưa triển khai runtime. Realtime giữ một API + SignalR/Redis bridge, không Backplane/Streams theo [RFC-003](../rfcs/003-single-api-signalr-redis-bridge.md); profile tải chưa benchmark.

## 1. Workspace và nguồn tiến độ

**Worktree triển khai chính cho cả ba:** `C:/Users/Admin/Documents/hoc/clawbot-worktrees/self-learning-lead-webhook`, branch `feat/self-learning-lead-webhook`, setup base main `d2d639e`. Đây chưa phải baseline production đã reconcile. [WORKSPACE.json](WORKSPACE.json) ghi nguồn/setup; task KL-01 đối chiếu baseline trước code.

| Ưu tiên | Chức năng | Ledger chuẩn trong worktree tích hợp | Điểm bắt đầu |
|---|---|---|---|
| 1 | Self-learning SPEC-18 | [KL TASKS](18-kb-conversation-learning/TASKS.md) | KL-01 / batch K-A |
| 2 | Lead độc lập SPEC-19 | [Lead TASKS](19-independent-lead-scoring/TASKS.md) | LS-01 sau candidate KL-15 |
| 3 | Webhook + Inbox SPEC-17 | [Webhook TASKS](17-webhook-realtime-inbox/TASKS.md) | WH-01/02 sau candidate Lead LS-16 |

Root và hai worktree cũ (`independent-lead-scoring`, `pancake-webhook-inbox`) là snapshot tham chiếu; không tiếp tục sửa runtime ở chúng. Task/evidence của cả ba được cập nhật tại worktree tích hợp để có một nguồn tiến độ. Giữ lịch sử setup LS-00/WH-00 và BASELINE.json cũ, không diễn giải baseline tests cũ là đã chạy ở worktree mới. Production documented source e3fbc01 + KB30m patches khác main; chỉ carry patch khi nguồn/reason/hash đã xác minh.

## 2. Phần dùng chung và thứ tự tích hợp

**Self-learning chạy trước trên SQL hiện có:** giữ Hangfire 30 phút; kiểm role/status/tenant/inbox và redact trong KL-01..05. Không bắt SPEC-18 chờ `InboxMessageCommitted`, Lead worker, webhook, thay poller hoặc sửa adapter. Owner echo không đủ bằng chứng vẫn là `unknown_owner`, không mặc định lời Sale đúng.

**Thứ tự triển khai:** hoàn thành candidate Self-learning tới KL-15, sau đó Lead tới LS-16, cuối cùng Webhook. KL-16/LS-17/WH-22 là bước production riêng, chỉ thực hiện khi người dùng yêu cầu; không cần deploy phase trước để viết phase sau. Có thể phát hành riêng từng chức năng đã đủ gate; không bắt chờ cả ba. WH-01 kiểm vendor chỉ làm sớm khi được giao rõ, không chiếm ưu tiên Self-learning.

**Phần dùng chung làm một lần:** KL-01 ghi baseline/schema/config/evidence dùng lại; LS-01 và WH-02 chỉ kiểm delta sau đó. KL-02 quản lý DDL/EF trước; số 0126/0127 chỉ dự kiến, kiểm số trống và thứ tự release thực tế. Không gộp candidate KB, receipt Lead và receipt webhook thành một bảng hoặc một loại chống trùng.

**Owner contract/outbox:** Lead LS-04..06 vẫn tạo `InboxMessageCommitted`, Source/AcceptedAt và sửa scope/outbox; Webhook reuse. Self-learning không tạo contract cạnh tranh. WH-02 kiểm candidate hiện có trong cùng worktree, không import/cherry-pick lại code đã có; chỉ nhập patch ngoài nếu có nguồn/hash và `git apply --check`. Không copy toàn bộ dirty root hoặc lấy worktree cũ bị deleted làm source deployment.

**Không chạy hai phiên sửa chung `DependencyInjection`, ingestor, contract, DbContext/migrations, API Program hoặc outbox interceptor cùng lúc.** Mỗi batch khép kín dưới đây là checkpoint review/test, không phải quyền deploy trung gian. Cùng một event fan-out tới queue Lead/Chat/notifier riêng; một subscriber ACK không hoàn thành việc của subscriber khác.

**Topology đã chốt:** một API active phục vụ SignalR; giữ Redis/cache/Pub/Sub bridge và RabbitMQ/MassTransit. Notification consumer dùng `IInboxNotifier` theo host: API trực tiếp Hub, AgentService qua Redis bridge → API relay → Hub. WH-07/WH-11 kiểm mỗi delivery một đường, duplicate/reconnect/Redis outage; WH-20 đo 20 tab trên một API; WH-21/22 kiểm topology trước promote. Không thêm Redis Backplane/Streams trong các batch hiện tại; tăng API active cần quyết định riêng. SPEC-19 giữ nguyên scoring/owner/new-only và độc lập với toggle Chat.

## 3. Các đợt Self-learning — ưu tiên thực hiện trước

| Batch | Task theo thứ tự | Điểm dừng/đầu ra |
|---|---|---|
| K-A | KL-01 → KL-03 | Baseline, schema/domain và episode đầy đủ ngữ cảnh. |
| K-B | KL-04 → KL-07 | Policy/selection có bằng chứng; ledger/checkpoint; job V2 off, lịch30 phút. |
| K-C | KL-08 → KL-09 | Gom câu lặp/gap và bảo vệ materialize/version KB. |
| K-D | KL-10 → KL-12 | API/UI đúng quyền, retention và counters/giới hạn tải. |
| K-E | KL-13 → KL-15 | Tích hợp local, pilot provider và candidate/runbook đã review. |
| K-F | KL-16 | Production rollout chỉ khi được yêu cầu; giữ quan sát hai lượt30 phút/restart. |

KL-00 chỉ setup workspace; task feature kế tiếp là **KL-01**. Không chuyển sang Lead/Webhook trong cùng phiên nếu chỉ được giao một KL task/batch. Tình trạng Qdrant/health có thể chặn pilot/release nhưng không bắt các task thuần/parser chờ triển khai webhook; ghi giới hạn từng lớp bằng chứng.

## 4. Các đợt Lead — sau Self-learning

| Batch | Task theo thứ tự | Điểm dừng/đầu ra |
|---|---|---|
| L-A | LS-01 → LS-03 | Baseline và parity/LLM scope thuộc Lead. |
| L-B | LS-04 → LS-06 | Schema/intent/provenance/outbox có SQL/RabbitMQ proof. |
| L-C | LS-07 → LS-10 | Consumer riêng, atomic/idempotent; gỡ phụ thuộc Chat. |
| L-D | LS-11 → LS-14 | Owner/page scope và seed8; retire history rescore. |
| L-E | LS-15 → LS-16 | Full gates local/release review; candidate được nghiệm thu. |
| L-F | LS-17 | Chỉ khi yêu cầu deploy riêng hoặc hoàn tất cùng W-H. |

LS-00 setup cũ đã DONE; các task feature chưa thực hiện. LS-01 có thể READY về đầu vào nhưng ưu tiên master plan vẫn là KL-01..15; không tự bắt đầu Lead trước. Nếu chỉ có một phiên ngắn, yêu cầu một LS-xx thay vì cả batch.

## 5. Các đợt Webhook — sau Lead

| Batch | Task theo thứ tự | Điểm dừng/đầu ra |
|---|---|---|
| W-A | WH-01 → WH-03 | Vendor auth/page coverage; kiểm nền Lead hiện có trong worktree tích hợp; normalizer/contracts. WH-02 chờ LS-16. |
| W-B | WH-04 → WH-07 | Durable webhook ingress, ACK nhanh và các subscriber độc lập. |
| W-C | WH-08 → WH-12 | Sale chat text hai chiều, safe-send/echo và SignalR/Redis bridge trên một API, khôi phục/quyền. |
| W-D | WH-13 → WH-16 | Lịch sử/đối soát đủ trang; chỉ gỡ poller khi page coverage đạt. |
| W-E | WH-17 → WH-19 | Nhận/gửi media và UI có quyền/capability. |
| W-F | WH-20 | Load/backpressure/reconnect-storm evidence cho10 Sale + dự phòng, một API active, không backplane/Streams. |
| W-G | WH-21 | Review release và rehearsed rollback. |
| W-H | WH-22 | Provider setup + production cutover khi được yêu cầu; rollout Lead chung phải đóng LS-17 bằng evidence. |

Giữ media/history đã có trong SPEC-17, không âm thầm loại bỏ khỏi phase. Đơn vị phát hành vẫn là application bundle đủ contract/schema/host/frontend theo PLAN, không deploy một queue rồi bỏ API/consumer lệch version.

## 6. Quy trình một phiên/một batch

1. Chỉ định task hoặc batch trong worktree tích hợp. Agent đọc master plan + ledger, chọn dependency đã DONE và ưu tiên Self-learning hiện tại. Một lúc chỉ một task IN_PROGRESS trên cả ba ledger.
2. Đánh IN_PROGRESS một task; làm test-first/implementation/verification trong phạm vi card. Batch chạy tuần tự từng task.
3. Ghi evidence local/fake/SQL/provider/production riêng; DONE chỉ sau gate. Có failure/blocker thì giữ dependency tiếp theo TODO và dừng batch.
4. Rà diff, cập nhật ledger/handoff, báo task/batch hoàn thành và còn thiếu. Dừng đúng ranh giới người dùng giao.

Mẫu giao việc:

```text
Implement KL-01 trong worktree self-learning-lead-webhook; chỉ task này, ghi evidence rồi dừng.
Implement batch K-B gồm KL-04..KL-07; kiểm gate từng task, dừng cuối batch hoặc khi có blocker.
Sau KL-15, implement LS-01 để kiểm delta baseline; không làm lại code Self-learning.
```

## 7. Quyết định đã chốt và gate còn lại

- [TRAFFIC](17-webhook-realtime-inbox/TRAFFIC.md) và RFC-003 chốt Webhook + HTTP send + SignalR/Redis bridge, một API active; không dùng Redis Backplane/Streams hoặc xây server raw WebSocket mới. SQL/outbox + RabbitMQ giữ công việc bền vững; UI refetch sau reconnect. Tải10 Sale/profile dự phòng vẫn cần đo.
- HMAC/provider callback và support cho page `pzl_` chưa được chứng minh bằng callback thật. Gate WH-01 phải đóng trước tin cậy ingestion/gỡ poller; xem [RESEARCH](17-webhook-realtime-inbox/RESEARCH.md).
- SPEC-19 hiện giữ history/reconciliation không chấm Lead. Nếu muốn reconciliation cứu **tin mới sau activation** cũng được chấm, cần duyệt policy riêng theo MessageId/cutoff; không tự coi backfill toàn lịch sử là tin mới. Hiện chưa đổi policy.
- Queue hiện hữu có thể tắc vì dependency dù CPU/RAM còn; cần xử lý nguyên nhân và có throughput/drain evidence trước hứa sức chịu tải. Tăng concurrency/đổi webhook không tự sửa dependency đang lỗi.
