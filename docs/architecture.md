# Kiến trúc hệ thống xử lý đơn hàng phân tán

Tài liệu này mô tả kiến trúc, luồng giao tiếp phân tán, hợp đồng dữ liệu, cách triển khai bằng Docker Compose và phân tích điểm lỗi của đồ án **Đề tài 01 - Hệ thống xử lý đơn hàng và thông báo trạng thái phân tán** (`HeThongDonHang.slnx`, .NET 10).

---

## 1. Tổng quan & khoanh vùng hệ thống

Hệ thống cho phép người dùng tạo đơn hàng, tra cứu trạng thái đơn và nhận cập nhật trạng thái theo thời gian thực mà không phải chờ xử lý xong ở request HTTP ban đầu hay liên tục tải lại trang (polling).

Các ranh giới giao tiếp chính trong hệ thống:
- **Ngoài cùng (Client ↔ Container qua cổng host)**: trình duyệt tải giao diện tĩnh và gọi REST API tới `http://localhost:5021`, đồng thời mở kết nối SignalR tới `http://localhost:5004/hubs/orders`.
- **Bên trong (Container ↔ Container qua mạng Docker `order-net`)**: các service .NET giao tiếp với `postgres` (cổng `5432`) và `rabbitmq` (cổng `5672`) bằng tên service (DNS nội bộ Docker), không dùng `localhost` hay IP cứng.

Luồng trạng thái đơn hàng:

```text
Pending -> Processing -> Completed
                      -> Failed
```

---

## 2. Sơ đồ kiến trúc tổng thể

```mermaid
flowchart LR
    Client["Web Client (Trình duyệt)"]

    subgraph DockerNet["Docker Network: order-net"]
        API["order-api (OrderService.Api :5021->8080)"]
        Worker["order-worker (OrderService.Worker)"]
        Noti["notification-service (NotificationService :5004->8080)"]
        Audit["audit-worker (AuditService.Worker)"]
        PG[("postgres (PostgreSQL 17 :5432)")]
        RMQ[("rabbitmq (RabbitMQ 3 :5672 / :15672)")]
    end

    Client -- "REST / HTTP (POST, GET /orders, /history, /config, /health)" --> API
    API -- "TCP / EF Core" --> PG
    API -- "AMQP (queue: order-processing)" --> RMQ
    RMQ -- "AMQP (consume, autoAck: false)" --> Worker
    Worker -- "TCP / EF Core" --> PG
    Worker -- "AMQP Fanout (exchange: order-events)" --> RMQ
    RMQ -- "AMQP (queue: notification-order-status)" --> Noti
    RMQ -- "AMQP (queue: audit-order-status)" --> Audit
    Audit -- "TCP / EF Core (OrderStatusHistories)" --> PG
    Noti -- "SignalR / WebSocket (/hubs/orders)" --> Client
```

---

## 3. Đối chiếu các thành phần

### 3.1. Các container khi chạy bằng `docker-compose.yml`

| Service | Image / Project | Cổng (Host:Container) | Phụ thuộc (`depends_on`) | Vai trò chính |
|---|---|---|---|---|
| `postgres` | `postgres:17-alpine` | `5432:5432` | — | Lưu trữ bền vững bảng `Orders`, `OrderItems`, `OrderStatusHistories`, `__EFMigrationsHistory` (volume `pgdata`). |
| `rabbitmq` | `rabbitmq:3-management-alpine` | `5672:5672`, `15672:15672` | — | Trung gian thông điệp cho hàng đợi `order-processing` và exchange `order-events`. |
| `order-api` | `src/OrderService.Api` (`aspnet:10.0`) | `5021:8080` | `postgres` (healthy), `rabbitmq` (healthy) | Cung cấp REST API, phục vụ web tĩnh `wwwroot/`, tự chạy EF Core migration khi khởi động, đẩy job tạo đơn vào RabbitMQ. |
| `order-worker` | `src/OrderService.Worker` (`runtime:10.0`) | Không mở cổng ngoài | `postgres` (healthy), `rabbitmq` (healthy), `order-api` (started) | Lắng nghe queue `order-processing`, giả lập xử lý bất đồng bộ, cập nhật trạng thái trong DB và phát event lên `order-events`. |
| `notification-service` | `src/NotificationService` (`aspnet:10.0`) | `5004:8080` | `rabbitmq` (healthy) | Lắng nghe event qua queue `notification-order-status` và đẩy thông báo realtime tới trình duyệt bằng SignalR Hub. |
| `audit-worker` | `src/AuditService.Worker` (`runtime:10.0`) | Không mở cổng ngoài | `postgres` (healthy), `rabbitmq` (healthy), `order-api` (started) | Subscriber thứ hai của `order-events` qua queue `audit-order-status`, ghi lịch sử thay đổi trạng thái vào bảng `OrderStatusHistories`. |

### 3.2. Các thư viện dùng chung (`src/BuildingBlocks/`)

| Project | Thành phần chính | Được tham chiếu bởi | Mục đích |
|---|---|---|---|
| `OrderSystem.Contracts` | `OrderStatus`, `RabbitMqNames`, `ProcessOrderMessage`, `OrderStatusChangedEvent` | `Infrastructure`, `Api`, `Worker`, `NotificationService`, `AuditService.Worker` | Giữ chung hợp đồng thông điệp, enum trạng thái và hằng số tên queue/exchange để tránh lệch giữa các service. |
| `OrderSystem.Infrastructure` | `Order`, `OrderItem`, `OrderStatusHistory`, `OrderDbContext`, `Migrations/`, `RabbitMqOptions`, `RabbitMqConnectionProvider` | `Api`, `Worker`, `AuditService.Worker` | Dùng chung thực thể DB, DbContext/migration và tiện ích kết nối RabbitMQ có retry backoff + jitter. |

*(Lưu ý: tên project dùng tiền tố `OrderSystem.*` thay vì `Order.*` để tránh trùng tên với entity `Order`.)*

---

## 4. Luồng xử lý chính (End-to-End)

```mermaid
sequenceDiagram
    participant C as Web Client
    participant A as order-api
    participant DB as postgres
    participant Q as rabbitmq
    participant W as order-worker
    participant N as notification-service
    participant AU as audit-worker

    C->>A: GET /config
    A-->>C: { notificationHubUrl }
    C->>N: Kết nối SignalR (/hubs/orders)

    C->>A: POST /orders (CreateOrderRequest)
    A->>A: Kiểm tra dữ liệu đầu vào (sai -> 400)
    A->>Q: Mở kết nối + channel (timeout 5s, lỗi -> 503)
    A->>DB: Lưu Order (Status = Pending) + OrderItems
    A->>Q: Publish ProcessOrderMessage (queue: order-processing, persistent)
    A-->>C: 201 Created (OrderResponse)

    Q->>W: Giao ProcessOrderMessage (prefetch=1, autoAck=false)
    W->>DB: Đọc Order, kiểm tra idempotency (Completed/Failed -> bỏ qua)
    W->>DB: Cập nhật Status = Processing
    W->>Q: Publish OrderStatusChangedEvent (exchange: order-events)
    par Hai subscriber độc lập
        Q->>N: Giao event (queue: notification-order-status)
        N->>C: SignalR "OrderStatusChanged" (Processing)
    and
        Q->>AU: Giao event (queue: audit-order-status)
        AU->>DB: Ghi OrderStatusHistories (Processing)
    end
    W->>W: Giả lập tác vụ chậm (Task.Delay 3 giây)
    W->>DB: Cập nhật Status = Completed (hoặc Failed nếu tên khách chứa "fail")
    W->>Q: Publish OrderStatusChangedEvent (exchange: order-events)
    W->>Q: BasicAck
    par Hai subscriber độc lập
        Q->>N: Giao event (queue: notification-order-status)
        N->>C: SignalR "OrderStatusChanged" (Completed / Failed)
    and
        Q->>AU: Giao event (queue: audit-order-status)
        AU->>DB: Ghi OrderStatusHistories (Completed / Failed)
    end
```

Diễn giải ngắn:
1. Khi mở trang `http://localhost:5021`, trình duyệt tải `index.html`, `style.css`, `app.js`, gọi `GET /config` để lấy địa chỉ SignalR Hub và `GET /orders` để hiển thị dữ liệu hiện có trong DB.
2. Khi tạo đơn, `order-api` kiểm tra đầu vào, kiểm tra mở được kết nối RabbitMQ trước khi ghi DB (tránh sinh đơn mồ côi khi broker đang tắt), lưu đơn ở trạng thái `Pending`, gửi `ProcessOrderMessage` bền vững vào queue `order-processing` rồi trả về `201 Created`.
3. `order-worker` xử lý đơn bất đồng bộ (tách rời thời gian với request HTTP của khách), lần lượt cập nhật `Processing` rồi `Completed` (hoặc `Failed` nếu tên khách có chữ `fail`), phát sự kiện `OrderStatusChangedEvent` lên exchange `order-events`, sau khi hoàn tất mới `BasicAck`.
4. `notification-service` nhận sự kiện qua queue riêng `notification-order-status` và đẩy `OrderStatusChanged` tới client qua SignalR mà không cần trình duyệt hỏi lặp.

---

## 5. Bảng ánh xạ Thành phần – Giao thức – MEP

| Tương tác | Bên gửi → Bên nhận | Giao thức | Kiểu trao đổi (MEP) | Đồng bộ / Bất đồng bộ | Ghi chú |
|---|---|---|---|---|---|
| Tạo & tra cứu đơn hàng | Web Client → `order-api` | REST / HTTP (JSON) | Request–Response | Đồng bộ | `POST /orders`, `GET /orders`, `GET /orders/{id}` |
| Lấy cấu hình hub | Web Client → `order-api` | REST / HTTP (JSON) | Request–Response | Đồng bộ | `GET /config` trả `notificationHubUrl` |
| Kiểm tra sức khỏe | Người vận hành → `order-api`, `notification-service` | REST / HTTP (JSON) | Request–Response | Đồng bộ | `GET /health` (`order-api` có kiểm tra kết nối DB) |
| Đọc/ghi đơn hàng | `order-api`, `order-worker` → `postgres` | TCP / PostgreSQL (EF Core) | Request–Response | Đồng bộ | Chỉ `order-api` chạy migration khi khởi động |
| Đẩy job xử lý đơn | `order-api` → `rabbitmq` (`order-processing`) | AMQP 0-9-1 | Point-to-point / Work Queue | Bất đồng bộ | Queue `durable: true`, message `Persistent: true` |
| Nhận & xử lý job | `rabbitmq` → `order-worker` | AMQP 0-9-1 | Work Queue (Competing Consumers) | Bất đồng bộ | `autoAck: false`, `prefetchCount: 1` |
| Phát sự kiện đổi trạng thái | `order-worker` → `rabbitmq` (`order-events`) | AMQP 0-9-1 (`Fanout`) | Publish–Subscribe | Bất đồng bộ | Độc lập với bên nhận; dễ gắn thêm subscriber mới |
| Nhận sự kiện thông báo | `rabbitmq` (`notification-order-status`) → `notification-service` | AMQP 0-9-1 | Publish–Subscribe | Bất đồng bộ | Queue bền vững riêng bind vào `order-events` |
| Nhận sự kiện ghi lịch sử | `rabbitmq` (`audit-order-status`) → `audit-worker` | AMQP 0-9-1 | Publish–Subscribe | Bất đồng bộ | Subscriber thứ 2 độc lập, không sửa `order-worker` |
| Đẩy trạng thái realtime | `notification-service` → Web Client | SignalR (WebSocket / fallback) | Server Push | Bất đồng bộ | Sự kiện `OrderStatusChanged`, hỗ trợ tự reconnect |

---

## 6. Thiết kế dữ liệu, API & hợp đồng thông điệp

### 6.1. Cơ sở dữ liệu (PostgreSQL)

Ba bảng chính (tạo từ EF Core migrations `20261221032100_Init` và `AddOrderStatusHistory`):
- **`Orders`**:
  - `Id` (`uuid`, PK)
  - `CustomerName` (`varchar(200)`, NOT NULL)
  - `CreatedAt` (`timestamp with time zone`, UTC)
  - `Status` (`varchar(50)`, lưu enum `OrderStatus` dưới dạng chuỗi: `Pending`, `Processing`, `Completed`, `Failed`)
- **`OrderItems`**:
  - `Id` (`int`, PK, identity)
  - `OrderId` (`uuid`, FK → `Orders.Id`, `ON DELETE CASCADE`)
  - `ProductName` (`varchar(200)`, NOT NULL)
  - `Quantity` (`int`, NOT NULL)
- **`OrderStatusHistories`**:
  - `Id` (`bigint`, PK, identity)
  - `OrderId` (`uuid`, FK → `Orders.Id`, `ON DELETE CASCADE`, có index)
  - `Status` (`varchar(50)`, chuỗi `OrderStatus`)
  - `ChangedAt` (`timestamp with time zone`, UTC)

### 6.2. REST API hiện có

| Service | Endpoint | Phản hồi chính | Ghi chú |
|---|---|---|---|
| `order-api` | `POST /orders` | `201 Created`, `400 Bad Request`, `503 Service Unavailable` | Kiểm tra tên khách, danh sách sản phẩm khác rỗng, số lượng `> 0`; trả `503` nếu RabbitMQ gián đoạn. |
| `order-api` | `GET /orders` | `200 OK` | Trả danh sách đơn hàng kèm `items`, sắp xếp mới nhất trước. |
| `order-api` | `GET /orders/{id:guid}` | `200 OK`, `404 Not Found` | Trả chi tiết một đơn hàng. |
| `order-api` | `GET /orders/{id:guid}/history` | `200 OK`, `404 Not Found` | Trả lịch sử đổi trạng thái của đơn hàng từ `OrderStatusHistories`, sắp xếp tăng dần theo `ChangedAt`. |
| `order-api` | `GET /config` | `200 OK` | Trả `{ notificationHubUrl }` để JS không hard-code URL. |
| `order-api` | `GET /health` | `200 Healthy`, `503 Unhealthy` | Kiểm tra kết nối PostgreSQL qua `CanConnectAsync`. |
| `notification-service` | `GET /health` | `200 Healthy` | Xác nhận dịch vụ thông báo đang chạy. |
| `notification-service` | `GET /` | `200 OK` | Chuỗi trạng thái `"NotificationService is running"`. |
| `notification-service` | `/hubs/orders` | SignalR Hub | Phát sự kiện `OrderStatusChanged` (`orderId`, `status`, `updatedAt`). |

### 6.3. Hợp đồng thông điệp (RabbitMQ)

- `ProcessOrderMessage(Guid OrderId, string CustomerName, DateTime CreatedAt)` — gửi tới queue `order-processing`.
- `OrderStatusChangedEvent(Guid OrderId, OrderStatus Status, DateTime UpdatedAt)` — phát lên exchange `order-events` (kiểu `Fanout`, bền vững).
- Tên queue và exchange tập trung tại `RabbitMqNames`: `order-processing`, `order-events`, `notification-order-status`, `audit-order-status`.

---

## 7. Triển khai bằng Docker & tách cấu hình

- **4 `Dockerfile` multi-stage riêng**: đặt tại `src/OrderService.Api/Dockerfile`, `src/OrderService.Worker/Dockerfile`, `src/NotificationService/Dockerfile`, `src/AuditService.Worker/Dockerfile`. Stage `build` dùng `mcr.microsoft.com/dotnet/sdk:10.0`; stage `runtime` dùng `aspnet:10.0` cho API/Notification và `runtime:10.0` gọn hơn cho 2 Worker.
- **Build context tại gốc repo (`.`)**: vì cả 4 service đều tham chiếu tới `src/BuildingBlocks/`, đặt `context: .` trong `docker-compose.yml` giúp Docker copy đúng các `.csproj` dùng chung.
- **`.dockerignore`**: loại bỏ `bin/`, `obj/`, `.git`, `.env`, `docs/` và `global.json` (tránh lệch bản patch SDK bên trong image `sdk:10.0`).
- **Tách cấu hình khỏi mã nguồn**:
  - `appsettings.json` để trống chuỗi kết nối / địa chỉ RabbitMQ / CORS.
  - Khi chạy local dùng `appsettings.Development.json`.
  - Khi chạy bằng Docker, `docker-compose.yml` đọc từ file `.env` (mẫu tại `.env.example`) và truyền biến môi trường theo quy ước .NET (`ConnectionStrings__DefaultConnection`, `RabbitMq__HostName`, `Cors__AllowedOrigins__0`, ...).
  - Trong mạng `order-net`, các service gọi nhau bằng `Host=postgres` và `HostName=rabbitmq`.
  - Riêng `NotificationHubUrl` giữ `http://localhost:5004/hubs/orders` vì **trình duyệt ở máy host** (không nằm trong mạng Docker) mới là nơi kết nối tới SignalR Hub.
- **Quyền chạy migration DB**: chỉ `order-api` chạy `db.Database.MigrateAsync()` (retry 10 lần, cách nhau 2s). `order-worker` không migrate để tránh tranh chấp khi hai tiến trình cùng khởi động.

---

## 8. Phân tích điểm lỗi, cơ chế phục hồi & đánh đổi kiến trúc

### 8.1. Các kịch bản lỗi đã xử lý và kiểm chứng

| Kịch bản lỗi | Hành vi thực tế của hệ thống | Cơ chế giảm thiểu trong code |
|---|---|---|
| **Dừng tạm `order-worker`** | `order-api` vẫn tạo đơn bình thường (`Pending`), message nằm an toàn trong queue `order-processing` (`Ready: 1`). Khi bật lại worker, đơn tồn đọng tự xử lý sang `Completed` và đẩy cập nhật SignalR về trình duyệt. | Queue `durable: true`, message `Persistent: true`, `autoAck: false`, `prefetchCount: 1`. |
| **Worker sập giữa chừng / nhận trùng message** | Chưa `BasicAck` nên broker giao lại message (at-least-once). Nếu đơn đã ở trạng thái `Completed` hoặc `Failed`, worker bỏ qua không ghi đè. | Kiểm tra idempotency ở `OrderProcessingConsumer`; không ACK khi bắt `OperationCanceledException` lúc tắt service. |
| **Dừng tạm `rabbitmq`** | `POST /orders` kiểm tra kết nối với timeout 5s rồi trả `503` (không lưu đơn mồ côi vào DB), trong khi `GET /orders` vẫn đọc bình thường từ PostgreSQL (lỗi một phần). | Timeout 5s + `maxRetries: 2` ở `OrderEndpoints`; Worker và Notification retry vô hạn với backoff + jitter để tự nối lại khi RabbitMQ bật lên. |
| **Container khởi động lệch nhịp** | Thực tế khi chạy `docker compose up --build -d`, `rabbitmq` báo `healthy` trước khi mở xong cổng AMQP `5672`. Worker và Notification vẫn tự kết nối thành công mà không cần khởi động lại tay. | `depends_on: condition: service_healthy`, `restart: on-failure`, retry migrate DB ở API và retry kết nối RabbitMQ (backoff `Math.Min(attempt * 2, 10)`s + jitter `0–500 ms`). |
| **Trình duyệt rớt kết nối SignalR** | Giao diện đổi badge sang `Đang kết nối lại...`; khi nối lại thành công sẽ gọi `loadOrders()` lấy trạng thái mới nhất từ PostgreSQL. | `withAutomaticReconnect()` ở `wwwroot/app.js`; DB là nguồn sự thật cuối cùng. |

### 8.2. Đánh đổi kiến trúc & hướng mở rộng

- **Loose Coupling (giảm phụ thuộc)**: API, Worker, Notification và Audit tách rời qua RabbitMQ. Thực tế `AuditService.Worker` được bổ sung làm subscriber thứ 2 (queue riêng `audit-order-status` bind vào exchange `order-events`) mà **không sửa dòng nào** của `OrderService.Worker`.
- **Independent Scalability (mở rộng độc lập)**: khi lượng đơn tăng đột biến, có thể tăng thêm instance `order-worker` (competing consumers) mà không cần nhân bản `order-api`.
- **Eventual Consistency (nhất quán sau cùng)**: đổi lấy tốc độ phản hồi nhanh và độ sẵn sàng khi worker bận/tắt, trạng thái đơn sẽ chuyển sang `Completed`/`Failed` sau vài giây thay vì hoàn tất ngay trong request `POST /orders`.
- **Giới hạn hiện tại & hướng phát triển thêm** (nếu cần mở rộng):
  - Đổi `order-events` từ `Fanout` sang `Topic` exchange với routing key (`order.status.completed`, `order.status.failed`) để subscriber lọc sự kiện linh hoạt hơn.
  - Dùng SignalR `Group` theo `orderId` thay vì `Clients.All` khi nhiều khách hàng dùng đồng thời.
  - Bổ sung `Idempotency-Key` cho `POST /orders`, Dead-Letter Queue (DLQ) thay cho `requeue: true` vô hạn khi gặp message lỗi cố định, và `CorrelationId` xuyên suốt log của các service.

---

## 9. Gợi ý ôn tập vấn đáp

1. **Vì sao phải tách thành nhiều service .NET mà không viết hết vào 1 project?**
   Tạo/xem đơn cần phản hồi nhanh (REST + DB), xử lý đơn chậm nên tách sang Worker chạy nền qua RabbitMQ, còn đẩy trạng thái realtime là kết nối dài (SignalR). Tách riêng giúp các phần không chặn nhau, dừng tạm Worker vẫn không làm chết API, và dễ mở rộng riêng Worker khi tải cao.
2. **Nếu tắt `order-worker` rồi tạo đơn thì chuyện gì xảy ra?**
   `order-api` vẫn lưu đơn với trạng thái `Pending` và đẩy `ProcessOrderMessage` bền vững vào queue `order-processing`. Message nằm chờ trong RabbitMQ; khi bật lại `order-worker`, đơn tồn đọng tự được lấy ra xử lý và đẩy trạng thái mới về web qua SignalR.
3. **Vì sao `order-worker` phải có kiểm tra idempotency?**
   Vì dùng `autoAck: false` (giao ít nhất một lần — *at-least-once*). Nếu worker xử lý dở hoặc sập trước khi `BasicAck`, RabbitMQ sẽ gửi lại message; kiểm tra `order.Status is Completed or Failed` giúp tránh xử lý lặp.
4. **Nếu tắt `rabbitmq` thì hệ thống còn chạy được gì?**
   `GET /orders` và `GET /health` của API vẫn chạy bình thường vì dữ liệu nằm ở PostgreSQL. `POST /orders` sẽ timeout sau 5 giây và trả `503` rõ ràng (không tạo đơn mồ côi). Worker và Notification chờ bằng retry backoff + jitter rồi tự kết nối lại khi RabbitMQ lên lại.
5. **Trong `docker-compose.yml`, vì sao DB dùng `Host=postgres` nhưng `NotificationHubUrl` lại dùng `http://localhost:5004`?**
   `order-api` và `order-worker` chạy **bên trong** mạng Docker `order-net` nên phân giải được tên service `postgres`/`rabbitmq`. Còn `NotificationHubUrl` trả về cho JavaScript chạy trên **trình duyệt ở máy host** (bên ngoài mạng Docker), nên phải dùng địa chỉ ánh xạ ra host là `localhost:5004`.
6. **Vì sao chỉ `order-api` chạy `Database.MigrateAsync()`?**
   Để tránh việc `order-api` và `order-worker` cùng tranh nhau áp dụng migration trên cùng database lúc mới khởi chạy. `order-api` có vòng lặp retry 10 lần chờ PostgreSQL sẵn sàng rồi mới migrate.
