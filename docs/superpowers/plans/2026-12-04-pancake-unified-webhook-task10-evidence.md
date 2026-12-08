# Task 10 evidence — 2026-12-06

Status: **LOCAL GATE VERIFIED; live vendor callback/timeout gate remains before production cutover.**

> **Update 2026-12-08 (post-review):** the inbound endpoint is back on MassTransit's default name
> `ChannelInboundMessage` (the queue production already runs), so `channel-inbound-message` below now reads
> `ChannelInboundMessage` (error queue `ChannelInboundMessage_error`). Renaming would have left the old durable
> queue bound and accumulating every inbound message with no consumer. The local broker gate must be re-run
> against the new name. Pancake polling is kept behind `Pancake:Polling:Enabled` (default `true`) until the
> live §8.1 gate passes.

## 1. Code & Topology
- API is the sole inbound consumer host (`ChannelInboundMessageConsumer` on queue `channel-inbound-message`); `AgentService` does not register it.
- RabbitMQ topology verified against live `rabbitmq:4.4-management-alpine` (`clawbot-webhook-gate-rabbit`):
  - Exchange `Clawbot.SharedKernel.Channels:ChannelInboundMessageReceived` (`durable: true`, `type: fanout`) -> bound to exchange `channel-inbound-message` (`durable: true`, `type: fanout`) -> bound to queue `channel-inbound-message` (`durable: true`).
  - Error queue `channel-inbound-message_error` (`durable: true`, 0 messages after clean run).
  - Publisher confirmations enabled (`PublisherConfirmation = true`), zero SQL `OutboxMessage` rows created (`initialOutbox == finalOutbox`).

## 2. Test & Verification Results
- **Broker/SQL Gate (`PancakeWebhookBrokerTests`)**:
  - `dotnet test tests/Clawbot.Infrastructure.Tests --filter "FullyQualifiedName~PancakeWebhookBrokerTests" --no-restore` against `clawbot-webhook-gate-sql` (SQL Server 2022, `webhook_gate` DB) and `clawbot-webhook-gate-rabbit` (RabbitMQ 4.4): **1 passed, 0 failed, 0 skipped** (24s).
  - Verified active delivery, worker stop -> publish -> broker restart (retained volume) -> worker restart -> delivery, replay dedup, `photo`/`video`/`audio`/`sticker`/`file` attachments, caption preservation, `IInboxNotifier` (6 calls), `IAiReplyDebouncer` (1 call), and 0 outbox rows.
- **Delivery & Recovery (`PancakeWebhookDeliveryTests` & `PancakeWebhookRecoveryTests`)**:
  - `dotnet test tests/Clawbot.Infrastructure.Tests --filter "FullyQualifiedName~PancakeWebhookDeliveryTests|FullyQualifiedName~PancakeWebhookRecoveryTests" --no-restore`: **10 passed, 0 failed, 0 skipped** (3s).
- **API Webhook & Guard (`Clawbot.Api.Tests`)**:
  - `dotnet test tests/Clawbot.Api.Tests/Clawbot.Api.Tests.csproj --filter "FullyQualifiedName~Webhook|FullyQualifiedName~Pancake"`: **118 passed, 0 failed, 0 skipped**.
- **Nginx Security (`deploy/nginx/clawbot.conf`)**:
  - `nginx -t` on `nginx:alpine`: syntax ok, test successful.
  - Live container test: `GET /webhooks/pancake/SECRET_TOKEN_12345?foo=bar` (200) and upstream 502 both logged as `"GET /webhooks/pancake/*** HTTP/1.1"` in `access_log`; 0 occurrences of `SECRET_TOKEN_12345` in `access_log` or `error_log` (`error_log /dev/null;` on `location ^~ /webhooks/pancake/`).
- **Frontend UI Contract Tests (Playwright, Node v22.23.5)**:
  - `e2e/inbox-webhook-media.spec.ts` & `e2e/inbox-webhook-reconnect.spec.ts`: **2 passed, 0 failed** (16.4s) with mocked `/api/inbox` and WebSocket.
- **Diff hygiene**:
  - `git diff --check`: exit 0.

## 3. Remaining Gate Before Live Cutover (SPEC §8.1)
- Real sanitized Pancake callback fixtures and vendor callback timeout verification against a live/staging endpoint remain required before production cutover and before removing `PancakePollingService` in production.
