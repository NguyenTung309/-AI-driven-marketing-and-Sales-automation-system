# Task 10 evidence — 2026-12-04

Status: **PARTIAL; cutover gate remains closed.**

- Code: API is the sole inbound consumer host; AgentService no longer registers `ChannelInboundMessageConsumer`. The queue name is `channel-inbound-message`. Production deployment now requires a durable queue, exactly one active consumer, and both RabbitMQ message-to-endpoint and endpoint-to-queue bindings after active startup and before promotion. Existing SQL bus outbox remains configured for other flows.
- Focused test: `dotnet test tests/Clawbot.Infrastructure.Tests --filter FullyQualifiedName~PancakeWebhookDeliveryTests --no-restore --verbosity quiet` exited 0: 3 passed, 0 failed, 0 skipped. `git diff --check` exited 0.
- Runtime limitation: `docker version` could not connect to Docker Desktop's Linux engine. Real broker confirmation, worker stop/restart, broker restart with retained volume, SQL row counts, provider call counts, error queue and media webhook-to-UI proof were **not run**. The API webhook integration filter was stopped after waiting for unavailable local SQL; it has no result. No production callback or provider request was made.
- Remaining Task 10 gate: run the real isolated broker/SQL fixture and media matrix from SPEC §8.1 with polling disabled; record queue/binding state, publish confirmation, durable delivery after both restarts, dedup and AI counts, redacted logs, and UI/reconnect observations. Verify actual Pancake callback timeout before live cutover. Task 11 must wait for these results.
