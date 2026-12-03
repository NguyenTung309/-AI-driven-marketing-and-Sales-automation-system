# SPEC-19 — Evidence và giới hạn xác minh

## 1. Cấu hình production đã thực hiện

- VPS mới, release pointer khi kiểm tra: `/etc/clawbot/releases/current` → `/etc/clawbot/releases/kb30m-20261105`. Đây không phải xác nhận release bằng HEAD local.
- Tenant `default`: trước thay đổi có **0 rule**, **0 lead**.
- Backup wrapper `/usr/local/bin/clawbot-backup` trả exit 0, gồm `RESTORE VERIFYONLY`; backup ID `20261105083132`.
- Transaction SERIALIZABLE provision đúng tám mã/điểm đã duyệt, generic `platform=NULL`, `is_active=1`; fail nếu gặp cấu hình conflict/duplicate. Không thêm `sends_dm`, không chấm lịch sử hoặc tạo lead.
- Apply thành công: **2026-11-05 15:33:40 giờ Việt Nam** (`08:33:40 UTC`).
- Verify lại: **2026-11-05 15:39:28 giờ Việt Nam** (`08:39:28 UTC`): SQL khớp đủ tám giá trị; authenticated `GET /api/lead-scoring-rules/` trả **HTTP 200**, đúng tám rule active/generic và trọng số của [SPEC §2](SPEC.md#2-quy-tắc-phải-giữ).
- Không sửa trạng thái Chat Agent hoặc deploy binary worker trong thao tác này.

Artifacts vận hành trên VPS, không chứa credential:

```text
/opt/clawbot/ops/lead-scoring-rules-20261105/
  apply-approved-eight.sql
  application.json
  verification.json
```

`application.json` giữ ID các rule thực sự insert. Nếu rollback cấu hình, chỉ xử lý các ID đó sau đối chiếu trạng thái, không restore cả database hoặc xóa rule chỉnh sửa sau này.

## 2. Không được suy ra từ kiểm tra trên

- Local gateway `/health/ready` trả **HTTP 500** cùng lần xác minh. Rules API 200 không chứng minh toàn hệ thống healthy; chưa kết luận root cause của health 500 trong phase này.
- Chưa gửi tin khách, chưa chạy E2E scoring hoặc kiểm tra bằng đăng nhập từng Sale trong thao tác provision.
- Khảo sát trước đó thấy Chat gRPC lỗi certificate `PartialChain`, Qdrant báo `Too many open files`; các lỗi này chưa được sửa trong SPEC-19. Không dùng chúng để khẳng định nguyên nhân trực tiếp health 500 nếu chưa trace health check.
- Chưa triển khai independent consumer, receipt, activation, outbox fix hoặc gỡ batch rescore. Tám rule là cấu hình đã có; không có nghĩa Lead sẽ được chấm khi Chat tắt ở runtime hiện tại.

## 3. Kiểm tra tài liệu

SPEC/PLAN được đối chiếu với source hiện tại và quyết định cuối của người dùng: giữ scoring semantics, scope Sale, owner theo page, new-only, không rescore. Checkbox implementation trong PLAN đều để trống. Kiểm tra đường dẫn, cross-reference và `git diff --check` được thực hiện khi hoàn tất lượt lập tài liệu; không ghi nhận build/test runtime là đã pass.

## 4. LS-00 — Worktree và baseline local

**Status:** DONE — chỉ chuẩn bị workspace, chưa implement luồng worker.

- Worktree: `C:/Users/Admin/Documents/hoc/clawbot-worktrees/independent-lead-scoring`.
- Branch: `feat/independent-lead-scoring`; base/main HEAD `d2d639e6b81c88b3cccd8d7bfbed54e2d5433cb2`.
- Tạo bằng `git worktree add -b feat/independent-lead-scoring ... d2d639e...`, exit0. Worktree cũ Pancake được giữ nguyên; không dùng các file deleted/dirty của checkout đó làm source candidate.
- Mang tài liệu SPEC-05/17/18/19, scoring skill, spec audit và hướng dẫn deployment để đọc context; không mang `.env`, credential, database, runtime dirty patches hoặc untracked runtime tests ở root.
- Metadata nguồn và hash runtime dirty tham chiếu nằm ở `BASELINE.json`. Đây là hồ sơ provenance local, không phải release manifest production.
- Baseline command tại worktree:

```powershell
dotnet test tests/Clawbot.Domain.Tests --filter "FullyQualifiedName~Leads" --logger "trx;LogFileName=lead-baseline.trx" --results-directory .tmp/lead-baseline --verbosity minimal
```

- Exit0; **27 passed / 0 failed / 0 skipped**. TRX tại `.tmp/lead-baseline/lead-baseline.trx` trong worktree. SDK9.0.306 theo rollForward repo, test assembly/runtime target net8.0.
- Chỉ bộ Domain Lead baseline được chạy; chưa có full build, Agents/API integration, SQL/RabbitMQ hoặc production test cho worker mới. Không suy ra independent scoring đã pass.
- Commit/push/deploy: chưa thực hiện. Tiếp theo **LS-01 READY**: đối chiếu production e3fbc01 + KB30m metadata trước khi triển khai tính năng; readiness500 vẫn chưa được kiểm tra lại ở lượt tạo worktree.

## 5. Quyết định realtime chung — chỉ tài liệu

Người dùng chốt ngày 2026-11-05: một API active + SignalR/Redis Pub/Sub bridge hiện có, không dùng Redis Backplane/Redis Streams theo [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md). Cập nhật SPEC/PLAN/TASKS và context trong hai worktree; giữ toàn bộ scoring/owner/new-only. Không thay runtime, migration, config production, commit/push/deploy hoặc chạy lại baseline tests vì thay đổi này chỉ là tài liệu. LS-00 vẫn DONE; LS-01 READY và các task implementation chưa thực hiện.

## 6. Đổi ưu tiên và workspace tích hợp — chỉ kế hoạch/setup

Self-learning được người dùng ưu tiên trước. Từ đây TASKS/evidence của cả ba chức năng ở `C:/Users/Admin/Documents/hoc/clawbot-worktrees/self-learning-lead-webhook`, branch `feat/self-learning-lead-webhook`; worktree Lead cũ giữ snapshot và LS-00/BASELINE.json giữ provenance cũ. Master plan chọn KL-01 trước; LS-01 vẫn READY về input nhưng làm sau KL-15 để kiểm delta baseline. Không chạy lại27 Lead baseline ở worktree tích hợp trong setup này, không sửa scoring/runtime/deploy.
