# SPEC-18 — Evidence và handoff

## 1. KL-00 — Workspace tích hợp

**Ngày:** 2026-11-05. **Status:** DONE, chỉ setup.

- Người dùng ưu tiên Self-learning trước; master plan điều phối Self-learning → Lead → Webhook.
- Worktree `C:/Users/Admin/Documents/hoc/clawbot-worktrees/self-learning-lead-webhook`, branch `feat/self-learning-lead-webhook`, setup base main `d2d639e6b81c88b3cccd8d7bfbed54e2d5433cb2`.
- Tạo bằng `git worktree add -b feat/self-learning-lead-webhook ... d2d639e...`, exit0. Hai worktree trước giữ làm snapshot; không copy code runtime dirty/tests/env từ root.
- Baseline tại worktree tích hợp:

```powershell
dotnet test tests/Clawbot.Domain.Tests --filter FullyQualifiedName~KbSuggestionTests --logger "trx;LogFileName=kb-baseline.trx" --results-directory .tmp/kb-baseline --verbosity minimal
```

- Exit0: **35 passed / 0 failed / 0 skipped**. TRX `.tmp/kb-baseline/kb-baseline.trx`; chỉ Domain KB baseline, không chứng minh feature mới/SQL/provider đã chạy.
- Source metadata và context ở [WORKSPACE.json](../WORKSPACE.json). Root/worktree runtime giữ nguyên; setup không có migration/seed/production mutation/commit/push/deploy.
- **Next: KL-01 READY**. Production baseline khác main và cron/role/status cần kiểm lại trước code. Known queue/Qdrant/health chưa được sửa trong setup; pilot/release phải có evidence riêng.
