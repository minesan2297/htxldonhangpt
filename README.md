# Hệ thống xử lý đơn hàng phân tán
Được thực hiện bởi sinh viên lớp CNTT K23C - Đinh Bách Hợp - DTC245201006 dưới sự giảng dạy và hướng dẫn của Tiến Sĩ Dương Thu Mây

## Kiến trúc hệ thống

```text
Web Client (wwwroot) -> OrderService.Api -> RabbitMQ (order-processing) -> OrderService.Worker
        ^                      |                                                    |
        |                      +------------------> PostgreSQL <--------------------+
        |                                               ^                           |
        |                                               |                           v
        +---- SignalR (/hubs/orders) <--- NotificationService <--- RabbitMQ (order-events)
                                                                        |
                                                                        +--> AuditService.Worker --> PostgreSQL (OrderStatusHistories)
```

Xem chi tiết sơ đồ luồng, bảng ánh xạ MEP và phân tích điểm lỗi tại [docs/architecture.md](docs/architecture.md).

### Các thành phần trong solution (`HeThongDonHang.slnx`)
- `src/BuildingBlocks/OrderSystem.Contracts`: enum `OrderStatus`, tên queue/exchange (`RabbitMqNames`), message `ProcessOrderMessage` và event `OrderStatusChangedEvent`.
- `src/BuildingBlocks/OrderSystem.Infrastructure`: entity `Order`/`OrderItem`, `OrderDbContext`, EF Core migrations và `RabbitMqConnectionProvider`.
- `src/OrderService.Api`: ASP.NET Core Minimal API tiếp nhận/tra cứu đơn hàng, tự migrate database khi khởi động, đẩy job vào RabbitMQ và phục vụ giao diện web tại `wwwroot/`.
- `src/OrderService.Worker`: Worker nền nhận job từ queue `order-processing`, cập nhật trạng thái đơn (`Pending -> Processing -> Completed / Failed`) và phát sự kiện lên exchange `order-events`.
- `src/NotificationService`: nhận sự kiện từ RabbitMQ qua queue `notification-order-status` và đẩy thông báo realtime tới client qua SignalR Hub (`/hubs/orders`).
- `src/AuditService.Worker`: subscriber thứ hai của exchange `order-events` (queue riêng `audit-order-status`), ghi lịch sử chuyển trạng thái đơn vào bảng `OrderStatusHistories`.

## Yêu cầu môi trường
- Docker Desktop (khuyên dùng để chạy toàn bộ 6 container)
- .NET 10 SDK (đã khóa phiên bản trong `global.json`, chỉ cần khi chạy local không qua Docker)

## Cách chạy

### Cách 1: Chạy toàn bộ hệ thống bằng Docker Compose (6 container)

1. Tạo file `.env` từ file mẫu:
```powershell
copy .env.example .env
```

2. Build và khởi chạy toàn bộ hệ thống (`postgres`, `rabbitmq`, `order-api`, `order-worker`, `notification-service`, `audit-worker`):
```powershell
docker compose up --build -d
```

3. Kiểm tra trạng thái và log:
```powershell
docker compose ps
docker compose logs -f order-api order-worker notification-service audit-worker
```

4. Dừng hệ thống:
```powershell
docker compose down
```

### Cách 2: Chạy 4 service local để phát triển

1. Tạo file `.env` và chỉ bật hạ tầng (`postgres`, `rabbitmq`):
```powershell
copy .env.example .env
docker compose up -d postgres rabbitmq
```

2. Cập nhật bảng database (lần đầu hoặc khi có migration mới):
```powershell
dotnet ef database update --project src/BuildingBlocks/OrderSystem.Infrastructure --startup-project src/OrderService.Api
```

3. Mở 4 terminal và chạy độc lập 4 service:
```powershell
# Terminal 1 - OrderService.Api (cổng 5021)
dotnet run --project src/OrderService.Api

# Terminal 2 - OrderService.Worker
dotnet run --project src/OrderService.Worker

# Terminal 3 - NotificationService (cổng 5004)
dotnet run --project src/NotificationService

# Terminal 4 - AuditService.Worker
dotnet run --project src/AuditService.Worker
```

## Địa chỉ truy cập & Endpoint chính
- **Giao diện web & REST API**: `http://localhost:5021`
- **SignalR Hub**: `http://localhost:5004/hubs/orders`
- **RabbitMQ Management**: `http://localhost:15672` (mặc định `guest` / `guest`)
- **Health check API**: `http://localhost:5021/health`
- **Health check Notification**: `http://localhost:5004/health`

### Các endpoint REST
- `POST /orders` — Tạo đơn hàng mới (`Pending`) và đẩy vào hàng đợi `order-processing` (trả `503` nếu RabbitMQ tạm dừng)
- `GET /orders` — Lấy danh sách đơn hàng
- `GET /orders/{id}` — Xem chi tiết một đơn hàng
- `GET /orders/{id}/history` — Xem lịch sử thay đổi trạng thái của một đơn hàng (do `AuditService.Worker` ghi nhận)
- `GET /config` — Trả về cấu hình `notificationHubUrl` cho giao diện web
- `GET /health` — Kiểm tra tình trạng dịch vụ

Có thể gửi request trực tiếp qua file `src/OrderService.Api/OrderService.Api.http`.

## Kiểm thử nhanh & khả năng chịu lỗi
1. **Luồng chuẩn**: mở `http://localhost:5021`, kiểm tra **SignalR: Đã kết nối**, tạo đơn bình thường (`Pending -> Processing -> Completed`) và đơn có chữ `fail` trong tên khách (`Pending -> Processing -> Failed`).
2. **Dừng tạm `order-worker`**:
   ```powershell
   docker compose stop order-worker
   ```
   Tạo 1–2 đơn hàng trên web (đơn ở trạng thái `Pending`, message được giữ trong queue `order-processing`). Bật lại worker:
   ```powershell
   docker compose start order-worker
   ```
   Các đơn tồn đọng sẽ được xử lý tiếp và đẩy cập nhật realtime về web.
3. **Dừng tạm `rabbitmq`**:
   ```powershell
   docker compose stop rabbitmq
   ```
   `POST /orders` trả `503` rõ ràng, trong khi `GET /orders` vẫn đọc được từ PostgreSQL. Bật lại:
   ```powershell
   docker compose start rabbitmq
   ```
   Worker, NotificationService và AuditService.Worker tự kết nối lại.
4. **Dừng tạm `audit-worker` (chứng minh Pub/Sub độc lập)**:
   ```powershell
   docker compose stop audit-worker
   ```
   Tạo 1 đơn hàng mới trên web — đơn vẫn chuyển `Completed` và đẩy SignalR bình thường, `GET /orders/{id}/history` tạm rỗng `[]` (sự kiện chờ trong queue `audit-order-status`). Bật lại:
   ```powershell
   docker compose start audit-worker
   ```
   `GET /orders/{id}/history` sẽ được ghi bù đủ 2 dòng (`Processing`, `Completed`).
