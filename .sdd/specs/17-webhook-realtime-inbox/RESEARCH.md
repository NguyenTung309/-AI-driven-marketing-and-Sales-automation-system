# Nghiên cứu hợp đồng Pancake Webhook và tải SignalR

Ngày đối chiếu: **2026-11-05**. Phạm vi: Pancake quản lý hội thoại (`pages.fm`), không dùng hợp đồng Pancake POS/CRM. Chỉ đọc tài liệu công khai và mã nguồn; chưa gọi tài khoản thật, bật webhook, đo tải VPS hay thay runtime.

## 1. Nguồn và mức chắc chắn

| Nguồn chính thức | Dùng để xác nhận |
|---|---|
| [Webhook OpenAPI YAML](https://developer.pancake.biz/openapi/webhook.yaml), [trang hiển thị](https://developer.pancake.biz/webhook) | Setup, event, payload, ACK, suspension |
| [REST OpenAPI YAML](https://developer.pancake.biz/openapi/openapi.yaml) | Token, giới hạn API, pagination, `personal_zalo` |
| [Công cụ Pancake](https://docs.pancake.biz/pancake/st-f7/st-p6?lang=en) | HTTPS callback và thao tác UI |
| [Lịch sử cập nhật Pancake](https://docs.pancake.biz/pancake/st-f13/st-p1?lang=en) | Bật/tắt từng event, lịch sử ngắt/kết nối |
| [Kết nối Zalo cá nhân](https://docs.pancake.biz/pancake/st-f1/st-p6/st-s6/st-ss2?lang=vi) | Pancake có tích hợp Zalo cá nhân |
| [Microsoft: SignalR hosting/scaling, ASP.NET Core 8](https://learn.microsoft.com/en-us/aspnet/core/signalr/scale?view=aspnetcore-8.0) | Socket, RAM, nhiều server, sticky sessions |
| [Microsoft: Redis backplane, ASP.NET Core 8](https://learn.microsoft.com/en-us/aspnet/core/signalr/redis-backplane?view=aspnetcore-8.0) | Phân phối event giữa instance, giới hạn khi Redis lỗi |

Hai trang developer chỉ chứa web component; đã đọc trực tiếp cả hai YAML qua HTTPS. Không lấy thông tin `X-Pancake-Signature` từ dự án bên thứ ba làm hợp đồng vendor.

## 2. Webhook: điều đã xác nhận

- Đăng ký URL trong **Settings → Tools → Webhook**, cần quyền admin. Callback dùng HTTPS. YAML ghi mỗi page bật webhook tốn **thêm 1 connection slot**; hướng dẫn Tools gọi tổng phân bổ là 2 slots. Nên hiểu là page thường 1 + webhook 1, và kiểm tra allocation thực tế trước bật. [Webhook YAML](https://developer.pancake.biz/openapi/webhook.yaml), [Tools](https://docs.pancake.biz/pancake/st-f7/st-p6?lang=en).
- Event được gửi bằng HTTP POST JSON. Endpoint nên trả **200 nhanh**, xử lý nền, ưu tiên dưới 5 giây và idempotent. Trong cửa sổ 30 phút, nếu tỷ lệ lỗi **>80%** đồng thời có **>=300 request lỗi**, webhook có thể bị tự ngắt; non-2xx, timeout và lỗi mạng đều tính lỗi. Bật lại thủ công tiếp tục **event mới**; tài liệu không hứa tự phát lại phần bị thiếu. [Webhook YAML](https://developer.pancake.biz/openapi/webhook.yaml).
- UI cho chọn từng event; `conversation` mặc định tắt theo cập nhật 2026-08-05. Cập nhật 2026-09-16 cho biết Settings History ghi việc tự ngắt/bật lại và admin có thể cấu hình khi subscription đủ điều kiện. [Changelog](https://docs.pancake.biz/pancake/st-f13/st-p1?lang=en).

### Payload cần phân biệt

| Event | Dữ liệu đã có trong schema chính thức | Hệ quả thiết kế |
|---|---|---|
| `messaging` | `page_id`, `event_type`, `data`; `data.message`, `data.conversation`, `data.post` cho comment; message có `id`, `conversation_id`, `message`, `inserted_at`, `from`, `attachments`, cờ edit/remove | Là tạo **hoặc cập nhật** tin. Giữ message key để upsert, nhưng không bỏ mọi lần cập nhật chỉ vì trùng message ID |
| `conversation` | `data.conversation`, `request_id`, `timestamp`; conversation có `version`, assignment, tags, seen, snippet | Chỉ áp dụng version lớn hơn version đã xử lý; tránh event cũ ghi đè |
| `connect_status` | `page_id`, `request_id`, `timestamp`, trạng thái connected/disconnected | Theo dõi nguồn mất kết nối |
| `post`, `subscription` | Cập nhật bài viết hoặc subscription | Không tự coi là tin khách mới đủ điều kiện tạo Lead |

Nguồn: [các schema/event trong Webhook YAML](https://developer.pancake.biz/openapi/webhook.yaml). `request_id`/`timestamp` được mô tả cho `conversation` và `connect_status`, không xuất hiện trong schema `messaging`; không mặc định mọi event đều có universal delivery ID. Tài liệu cũng không quy định retry count, backoff, thời hạn lưu, thứ tự tổng thể hoặc exactly-once. Thiết kế dedup/recovery phải chịu duplicate và thiếu event; lịch retry cụ thể vẫn chưa xác nhận.

## 3. Điểm chặn: xác thực nguồn chưa có hợp đồng chính thức

Toàn bộ Webhook YAML hiện đọc được **không khai báo signature header, thuật toán HMAC, secret, authorization hoặc cơ chế challenge/verify**. Hình [setup chính thức](https://statics.pancake.vn/pancake-docs/2025/6/26/SCR-20250626-jxxi.png) chỉ thấy callback URL và nút Verify and Save; không đủ suy ra request verification phải là GET hay POST, body gì, hoặc secret ở đâu. Đây là **thiếu bằng chứng**, không phải kết luận Pancake không ký webhook.

Mã hiện có yêu cầu HMAC-SHA256: `src/gateway/Clawbot.Gateway/Middleware/PancakeHmacMiddleware.cs` nhận `X-Pancake-Signature`/`X-Hub-Signature-256` và so hex; `src/shared/Clawbot.Infrastructure/Channels/Pancake/PancakeChannelAdapter.cs` xác thực header/encoding theo cấu hình tenant. Chưa có nguồn vendor chứng minh các lựa chọn này khớp dịch vụ thật. Không được tuyên bố HMAC hiện tại đã tương thích Pancake; cũng không bỏ xác thực để chạy được.

**Gate trước triển khai live:** xác nhận với Pancake hoặc thu capture đã che dữ liệu từ callback kiểm chứng: phương thức/body Verify and Save; header thật; bytes được ký; secret cấp/cấu hình ở đâu; prefix/encoding; replay protection. Nếu vendor không cung cấp chữ ký, cần quyết định phương thức xác thực callback được vendor hỗ trợ và kiểm thử trước bật ingestion tin cậy. Các fixture tự ký chỉ chứng minh logic nội bộ.

## 4. Zalo OA và Zalo cá nhân `pzl_`

- REST docs nêu Zalo OA trong danh sách page; tài liệu Pancake hướng dẫn kết nối cả Zalo cá nhân. REST schema còn có `personal_zalo` trong giới hạn số media khi gửi. Điều này xác nhận tích hợp sản phẩm/API, **chưa chứng minh webhook cho mọi nền tảng**. [REST YAML](https://developer.pancake.biz/openapi/openapi.yaml), [Zalo cá nhân](https://docs.pancake.biz/pancake/st-f1/st-p6/st-s6/st-ss2?lang=vi).
- Webhook YAML không có `zalo`, `personal_zalo`, `pzl`, hoặc ma trận nền tảng/event; ví dụ messaging là TikTok và một số event khác là Facebook. Chưa thể kết luận Zalo OA và page `pzl_` đều đẩy tin/echo/edit/attachment/nhóm giống nhau. Cần gate capability riêng cho đúng loại page trước cắt live polling.
- Public REST API giới hạn **5 calls/page/giây**; token page dùng query `page_access_token`, không phải Authorization header. History/reconciliation phải phân trang và dùng chung ngân sách với gửi tin. Đây là auth **REST gọi ra**, không phải chứng cứ cho auth webhook gọi vào. [REST YAML](https://developer.pancake.biz/openapi/openapi.yaml).

## 5. SignalR có làm quá tải VPS không?

**Có thể**, nhưng chưa có số đo để kết luận VPS hiện tại chịu bao nhiêu kết nối. Microsoft xác nhận SignalR giữ kết nối persistent, tốn socket và RAM cả lúc nhàn rỗi; có thể ảnh hưởng ứng dụng khác chung máy. Với nhiều instance, cần backplane để event đến client đang ở instance khác; thường cần sticky sessions, trừ các ngoại lệ được tài liệu mô tả. [Microsoft scale](https://learn.microsoft.com/en-us/aspnet/core/signalr/scale?view=aspnetcore-8.0).

Redis backplane không thay thế durable inbox: không buffer để phát lại event gửi khi Redis ngắt. Redis nên gần app cùng datacenter. Client reconnect vẫn cần refetch/cursor từ DB. [Microsoft Redis backplane](https://learn.microsoft.com/en-us/aspnet/core/signalr/redis-backplane?view=aspnetcore-8.0).

**Suy luận áp dụng cho kế hoạch:** tách Lead worker giúp ingress ACK không đợi AI, cho phép giới hạn concurrency và dồn backlog; nếu cùng VPS thì CPU/RAM/DB vẫn dùng chung. Tải realtime tăng theo event rate × số client nhận × kích thước payload. Vì vậy gửi notification nhỏ theo tenant/inbox/conversation được cấp quyền, tránh broadcast toàn hệ thống, lấy nội dung/history qua API phân trang. Đo connections, CPU/RAM, network, queue lag, thời gian ACK p95/p99 và DB trước quyết định tách máy hoặc thêm backplane. Worktree chỉ cách ly source code; không cách ly runtime hay tăng tài nguyên VPS.

## 6. Những điều chưa kiểm tra

Chưa thử callback trên page thật, xác minh chữ ký vendor, retry schedule, `pzl_`/Zalo OA event coverage, echo/edit/group/media parity; chưa benchmark VPS hay xác nhận gói tài khoản. Không có runtime code, migration, deploy hoặc thay cấu hình provider trong nghiên cứu này.

## 7. Quyết định sau nghiên cứu — 2026-11-05

Người dùng chốt **một API active, SignalR + Redis Pub/Sub bridge hiện có, không dùng Redis Backplane/Redis Streams** theo [RFC-003](../../rfcs/003-single-api-signalr-redis-bridge.md). Kiểm tra VPS sau nghiên cứu lúc 17:35 thấy một API; evidence tại [TRAFFIC §3.4](TRAFFIC.md#34-snapshot-số-api-instance1735-giờ-việt-nam). Các mô tả backplane ở trên là khả năng scale-out tham khảo, không phải task cài đặt trong phase hiện tại. Redis bridge không giữ backlog; UI tải bù từ SQL qua API. Vendor auth/page coverage và benchmark vẫn chưa được xác minh bởi quyết định này.
