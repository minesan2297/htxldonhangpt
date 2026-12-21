# Hệ thống xử lý đơn hàng phân tán
Được thực hiện bởi sinh viên lớp CNTT K23C - Đinh Bách Hợp - DTC245201006 dưới sự giảng dạy và hướng dẫn của Tiến Sĩ Dương Thu Mây

## Yêu cầu môi trường
- .NET 10 SDK
- Docker Desktop

## Cách chạy (giai đoạn hiện tại: OrderService.Api + PostgreSQL)

1. Tạo file `.env` từ mẫu:
```powershell
copy .env.example .env
```

2. Khởi chạy PostgreSQL bằng Docker Compose:
```powershell
docker compose up -d
```

3. Cập nhật bảng database bằng EF Core migration:
```powershell
dotnet ef database update --project src/BuildingBlocks/OrderSystem.Infrastructure --startup-project src/OrderService.Api
```

4. Chạy `OrderService.Api`:
```powershell
dotnet run --project src/OrderService.Api
```

API chạy mặc định tại `http://localhost:5021`.

## Các endpoint hiện có
- `POST /orders` — Tạo đơn hàng mới (trạng thái ban đầu `Pending`)
- `GET /orders` — Lấy danh sách đơn hàng
- `GET /orders/{id}` — Xem chi tiết một đơn hàng

Có thể dùng file `src/OrderService.Api/OrderService.Api.http` để gửi request thử.
