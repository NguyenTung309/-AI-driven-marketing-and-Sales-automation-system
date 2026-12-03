# RFC-003 — SignalR và Redis bridge với một API instance

- **Status:** ACCEPTED — người dùng chốt ngày 2026-11-05; chỉ cập nhật thiết kế, chưa implement/deploy.
- **Phạm vi:** SPEC-17 realtime/Inbox và tương thích SPEC-19 Lead độc lập.
- **Thay thế:** yêu cầu Redis Backplane vô điều kiện trước staging/production trong ADR-004; làm rõ mục Redis ở Constitution Article 1. Các quy tắc bảo mật và release khác được giữ.

## Cơ sở quyết định

Người dùng dự kiến khoảng 10 Sale mở Inbox cùng lúc. Kiểm tra VPS chỉ đọc lúc 17:35 ngày 05/11/2026 (10:35 UTC) thấy một container API `clawbot-production-api-1`; Gateway và AgentService là ứng dụng khác, không phải API replica. Đây là snapshot topology, không phải benchmark sức chịu tải.

## Các phương án

| Phương án | Đánh giá |
|---|---|
| SignalR hiện có + Redis Pub/Sub bridge, một API | Được chọn; tái sử dụng đường worker → API và Hub/client hiện có. |
| Redis Backplane chuẩn | Chưa dùng trong phase này; hiện không có nhiều API instance cần phân phối kết nối. |
| Redis Streams hoặc dịch vụ realtime mới | Không bổ sung; RabbitMQ + MassTransit đang đảm nhiệm công việc nền. |

## Quyết định và đường đi

1. Giữ đúng **một API instance active phục vụ Inbox Hub** trong staging/production của phase này. Candidate passive không nhận traffic người dùng. Mở rộng API là quyết định kiến trúc riêng, không tự bật backplane.
2. Webhook → SQL receipt/outbox → RabbitMQ; sau ingest, message + intent/outbox tạo công việc Lead, Chat và notification độc lập. Lead tự chấm tin mới dù Chat tắt; Chat giữ guards và toggle hiện có.
3. Consumer notification gọi `IInboxNotifier` theo host: tại API dùng `SignalRInboxNotifier`; tại AgentService dùng `RedisBridgeInboxNotifier` → Redis Pub/Sub → `RedisInboxEventRelay` tại API → SignalR. Một delivery dùng một đường thông báo; relay không phát vòng lại bus/bridge. UI hợp nhất redelivery theo định danh.
4. Sale gửi qua HTTP → SQL pending/outbox → outbound worker → Pancake. Tái sử dụng Redis cho cache/bridge; không cấu hình `AddStackExchangeRedis` hoặc thêm Redis Streams.
5. SQL là nguồn dữ liệu chuẩn; Redis Pub/Sub/SignalR không có cam kết phát lại. Sau reconnect/mở lại trang, UI tải bù qua API/cursor. Lỗi push không được rollback message hoặc ngăn Lead/Chat xử lý; UI thể hiện kết nối suy giảm.

## Gate và giới hạn

- WH-07/WH-11: kiểm tra notification từ cả hai host, quyền hai Sale/hai page, duplicate/reconnect và Redis outage; không nhân thông báo qua hai đường cho cùng delivery.
- WH-20: đo một API, 20 tab synthetic cùng các profile trong TRAFFIC; chưa có kết quả benchmark.
- WH-21/WH-22: xác minh đúng một API nhận traffic/hub; health, backup, webhook auth và coverage page `pzl_` vẫn là gate.
- Nếu cần nhiều API active, review lại routing/fan-out, quyền, reconnect và failover trước khi nhân container. Quyết định này không cung cấp HA; một API lỗi có thể gián đoạn truy cập.

Chi tiết thực hiện: [PLAN-17](../specs/17-webhook-realtime-inbox/PLAN.md), [TASKS-17](../specs/17-webhook-realtime-inbox/TASKS.md), [TRAFFIC](../specs/17-webhook-realtime-inbox/TRAFFIC.md).
