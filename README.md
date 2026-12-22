# Hệ thống xử lý đơn hàng phân tán
Được thực hiện bởi sinh viên lớp CNTT K23C - Đinh Bách Hợp - DTC245201006 dưới sự giảng dạy và hướng dẫn của Tiến Sĩ Dương Thu Mây

## Kiến trúc hệ thống

```text
Web Client (wwwroot) -> OrderService.Api -> RabbitMQ (order-processing) -> OrderService.Worker
        ^                      |                                                    |
        |                      +------------------> PostgreSQL <--------------------+
        |                                                                           |
        +---- SignalR (/hubs/orders) <--- NotificationService <--- RabbitMQ (order-events)
```

### Các thành phần trong solution (`HeThongDonHang.slnx`)
- `src/BuildingBlocks/OrderSystem.Contracts`: enum `OrderStatus`, tên queue/exchange (`RabbitMqNames`), message `ProcessOrderMessage` và event `OrderStatusChangedEvent`.
- `src/BuildingBlocks/OrderSystem.Infrastructure`: entity `Order`/`OrderItem`, `OrderDbContext`, EF Core migrations và `RabbitMqConnectionProvider`.
- `src/OrderService.Api`: ASP.NET Core Minimal API tiếp nhận/tra cứu đơn hàng, đẩy job vào RabbitMQ và phục vụ giao diện web tại `wwwroot/`.
- `src/OrderService.Worker`: Worker nền nhận job từ queue `order-processing`, cập nhật trạng thái đơn (`Pending -> Processing -> Completed / Failed`) và phát sự kiện lên exchange `order-events`.
- `src/NotificationService`: nhận sự kiện từ RabbitMQ qua queue `notification-order-status` và đẩy thông báo realtime tới client qua SignalR Hub (`/hubs/orders`).

## Yêu cầu môi trường
- .NET 10 SDK (đã khóa phiên bản trong `global.json`)
- Docker Desktop

## Cách chạy (giai đoạn hiện tại: chạy hạ tầng bằng Docker, 3 service chạy local)

1. Tạo file `.env` từ file mẫu:
```powershell
copy .env.example .env
```

2. Khởi chạy PostgreSQL và RabbitMQ bằng Docker Compose:
```powershell
docker compose up -d
```

3. Cập nhật bảng database bằng EF Core migration (chạy lần đầu):
```powershell
dotnet ef database update --project src/BuildingBlocks/OrderSystem.Infrastructure --startup-project src/OrderService.Api
```

4. Mở 3 terminal và chạy độc lập 3 service:
```powershell
# Terminal 1 - OrderService.Api (cổng 5021)
dotnet run --project src/OrderService.Api

# Terminal 2 - OrderService.Worker
dotnet run --project src/OrderService.Worker

# Terminal 3 - NotificationService (cổng 5004)
dotnet run --project src/NotificationService
```

## Địa chỉ truy cập & Kiểm thử
- **Giao diện web & REST API**: `http://localhost:5021`
- **SignalR Hub**: `http://localhost:5004/hubs/orders`
- **RabbitMQ Management**: `http://localhost:15672` (mặc định `guest` / `guest`)

### Các endpoint REST chính
- `POST /orders` — Tạo đơn hàng mới (`Pending`) và đẩy vào hàng đợi `order-processing`
- `GET /orders` — Lấy danh sách đơn hàng
- `GET /orders/{id}` — Xem chi tiết một đơn hàng
- `GET /config` — Trả về cấu hình `notificationHubUrl` cho giao diện web

### Kịch bản thử nhanh
1. Mở `http://localhost:5021`, kiểm tra góc trên phải hiện **SignalR: Đã kết nối**.
2. Tạo đơn với tên khách hàng bình thường -> trạng thái tự cập nhật realtime `Pending -> Processing -> Completed` sau 3 giây.
3. Tạo đơn có chữ `fail` trong tên khách hàng -> trạng thái tự cập nhật `Pending -> Processing -> Failed`.
4. Có thể gửi request trực tiếp qua file `src/OrderService.Api/OrderService.Api.http`.
