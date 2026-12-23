# Đề tài 20 — Hệ thống Thư viện và Đặt mượn Sách Phân tán

- **Học phần:** Phát triển ứng dụng phân tán
- **Sinh viên:** Ma Thị Thanh Tú (`DTC245200587`)
- **Repository:** `https://github.com/Thanhtu278/DTC245200587-distributed-library`
- **Nền tảng:** C#, .NET 10, ASP.NET Core Minimal API, EF Core 10 + SQL Server 2022, RabbitMQ 4, Docker Compose

---

## 1. Kiến trúc hệ thống

Hệ thống tách biệt các thành phần độc lập theo kiến trúc phân tán kết hợp **REST API (đồng bộ)** và **Message Broker RabbitMQ (bất đồng bộ)**:

```text
Library.Client (Console)
        │  REST (HTTP/JSON + X-Correlation-Id)
        ▼
  Library.Api (ASP.NET Core Minimal API) ──► RabbitMQ (library.events -> reservation.requests)
        │                                                   │
        │ EF Core (Read/Write Pending,                      │ Consume (Manual ACK/NACK)
        │          Borrow, Return)                          ▼
        │                                        Reservation.Worker (.NET Worker)
        │                                                   │
        ▼                                                   ▼  Transaction + UPDLOCK, ROWLOCK
   SQL Server 2022 (Books, Users, Reservations) ◄───────────┘
```

```mermaid
flowchart LR
    Client["Library.Client (Console App)"] -->|REST HTTP| Api["Library.Api (Minimal API)"]
    Api -->|Publish Persistent Event| MQ["RabbitMQ (library.events / reservation.requests)"]
    MQ -->|Consume Manual ACK/NACK| Worker["Reservation.Worker (BackgroundService)"]
    Api -->|EF Core| DB[("SQL Server 2022")]
    Worker -->|Transaction + UPDLOCK, ROWLOCK| DB
```

### Vòng đời 5 trạng thái đặt mượn
1. `Pending` — `Library.Api` tiếp nhận yêu cầu (`POST /reservations`), lưu DB và đẩy event vào RabbitMQ, trả `202 Accepted`.
2. `Reserved` — `Reservation.Worker` khóa dòng sách trong transaction, xác nhận còn bản khả dụng (`AvailableCopies > 0`), giảm 1 bản và giữ sách.
3. `Rejected` — `Reservation.Worker` kiểm tra thấy hết bản khả dụng (`AvailableCopies == 0`) nên từ chối yêu cầu.
4. `Borrowed` — Người dùng đến thư viện nhận sách (`POST /reservations/{id}/borrow`, chỉ hợp lệ từ `Reserved`).
5. `Returned` — Người dùng trả sách (`POST /reservations/{id}/return`, chỉ hợp lệ từ `Borrowed`, hoàn lại `+1` vào `AvailableCopies`).

---

## 2. Cấu trúc thư mục

```text
DTC245200587-distributed-library/
├── DistributedLibrary.sln
├── .env.example                          # Mẫu biến môi trường (không commit .env thật)
├── .gitignore
├── .dockerignore
├── docker-compose.yml                    # Điều phối db, rabbitmq, library-api, reservation-worker
├── README.md
├── docs/
│   └── REPORT.md                         # Bản nháp báo cáo bài tập lớn đầy đủ
└── src/
    ├── Library.Shared/                   # Domain models, EF Core DbContext, Seeder, DTOs, RabbitMQ contract
    ├── Library.Api/                      # ASP.NET Core Minimal API + RabbitMQ publisher + Dockerfile
    ├── Reservation.Worker/               # Background Worker + RabbitMQ consumer + DB row locking + Dockerfile
    └── Library.Client/                   # Console App tương tác REST API & demo đồng thời
```

---

## 3. Cấu hình biến môi trường

Toàn bộ mật khẩu, connection string, địa chỉ RabbitMQ và cổng dịch vụ đều được tách khỏi mã nguồn.

### Bước 1: Tạo file `.env` từ mẫu

**Windows (PowerShell):**
```powershell
Copy-Item .env.example .env
```

**Linux / macOS:**
```bash
cp .env.example .env
```

> Lưu ý: File `.env` đã được đưa vào `.gitignore` để không bao giờ lộ secret lên GitHub.

### Danh sách biến môi trường trong `.env`

| Biến | Ý nghĩa | Giá trị mẫu |
| --- | --- | --- |
| `MSSQL_SA_PASSWORD` | Mật khẩu tài khoản `sa` của SQL Server (đủ độ mạnh) | `Library@Strong2026!` |
| `DB_NAME` | Tên cơ sở dữ liệu | `DistributedLibraryDb` |
| `DB_PORT` | Cổng SQL Server ánh xạ ra host | `1433` |
| `RABBITMQ_USER` | Tài khoản đăng nhập RabbitMQ | `library_user` |
| `RABBITMQ_PASS` | Mật khẩu RabbitMQ | `Rabbit@Strong2026!` |
| `RABBITMQ_VHOST` | Virtual host của RabbitMQ | `/` |
| `RABBITMQ_AMQP_PORT` | Cổng AMQP | `5672` |
| `RABBITMQ_MGMT_PORT` | Cổng giao diện quản trị Web RabbitMQ | `15672` |
| `RABBITMQ_EXCHANGE` | Tên Direct Exchange | `library.events` |
| `RABBITMQ_QUEUE` | Tên Durable Queue | `reservation.requests` |
| `RABBITMQ_ROUTING_KEY` | Routing key cho yêu cầu đặt mượn | `reservation.requested` |
| `LIBRARY_API_PORT` | Cổng HTTP của `Library.Api` trên máy host | `5080` |
| `LIBRARY_API_BASE_URL` | Base URL dùng cho `Library.Client` | `http://localhost:5080` |

---

## 4. Khởi chạy hệ thống với Docker Compose

### Yêu cầu môi trường
- Docker Desktop (có Docker Compose v2)
- .NET 10 SDK (để chạy `Library.Client` trên máy cục bộ hoặc build/test)

### Khởi chạy toàn bộ stack (DB + RabbitMQ + API + Worker)

```powershell
# 1. Tạo file .env (nếu chưa có)
Copy-Item .env.example .env

# 2. Build và khởi chạy toàn bộ container
docker compose up --build -d

# 3. Kiểm tra trạng thái container & healthcheck
docker compose ps

# 4. Theo dõi log thời gian thực luồng API -> RabbitMQ -> Worker -> DB
docker compose logs -f library-api reservation-worker
```

Các địa chỉ truy cập sau khi khởi chạy thành công:
- **Library API:** `http://localhost:5080`
- **Health check:** `http://localhost:5080/health`
- **OpenAPI JSON:** `http://localhost:5080/openapi/v1.json`
- **RabbitMQ Management UI:** `http://localhost:15672` (đăng nhập bằng `RABBITMQ_USER` / `RABBITMQ_PASS` trong `.env`)

Dừng hệ thống:
```powershell
docker compose down
# Hoặc xóa cả volume dữ liệu để reset hoàn toàn về dữ liệu mẫu ban đầu:
docker compose down -v
```

---

## 5. Chạy Console Client (`Library.Client`)

```powershell
# Chạy với URL mặc định (http://localhost:5080 từ appsettings.json)
dotnet run --project src/Library.Client

# Hoặc truyền URL qua biến môi trường
$env:LIBRARY_API_BASE_URL="http://localhost:5080"
dotnet run --project src/Library.Client

# Hoặc truyền trực tiếp qua tham số --api
dotnet run --project src/Library.Client -- --api http://localhost:5080
```

Dữ liệu mẫu được seed tự động khi khởi động lần đầu:
- **Users:** `1` (`DTC245200587` - Ma Thị Thanh Tú), `2` (`DTC245200101` - Trần Minh Quân), `3` (`DTC245200102` - Lê Thị Thu Hà).
- **Books:**
  - `1`: *Clean Architecture* (`3/3` bản khả dụng)
  - `2`: *Designing Data-Intensive Applications* (`2/2` bản khả dụng)
  - `3`: *Distributed Systems: Principles and Paradigms* (`1/1` bản khả dụng — phù hợp test đặt mượn tranh chấp/race condition)
  - `4`: *Domain-Driven Design* (`0/1` bản khả dụng — đã có 1 lượt `Borrowed` mẫu của User 2, phù hợp test trạng thái `Rejected`)
  - `5`: *ASP.NET Core in Action* (`4/4` bản khả dụng)
  - `6`: *RabbitMQ in Depth* (`2/2` bản khả dụng)

---

## 6. Danh sách API và ví dụ kiểm thử

| Method | Endpoint | Mô tả | Mã phản hồi chính |
| --- | --- | --- | --- |
| `GET` | `/health` | Kiểm tra sức khỏe API và kết nối SQL Server | `200 OK` / `503` |
| `GET` | `/books` | Danh sách sách và số bản khả dụng (hỗ trợ `?search=`) | `200 OK` |
| `GET` | `/books/{id}` | Chi tiết sách, số bản khả dụng và thống kê trạng thái | `200 OK` / `404` |
| `GET` | `/users` | Danh sách người dùng mẫu | `200 OK` |
| `POST` | `/reservations` | Tạo đặt mượn `Pending`, đẩy event vào RabbitMQ | `202 Accepted` |
| `GET` | `/reservations/{id}` | Tra cứu trạng thái chi tiết yêu cầu đặt mượn | `200 OK` / `404` |
| `GET` | `/users/{userId}/reservations` | Lịch sử đặt/mượn của người dùng (hỗ trợ `?status=`) | `200 OK` / `404` |
| `POST` | `/reservations/{id}/borrow` | Xác nhận nhận sách (`Reserved` -> `Borrowed`) | `200 OK` / `409` |
| `POST` | `/reservations/{id}/return` | Xác nhận trả sách (`Borrowed` -> `Returned`, hoàn `+1` bản) | `200 OK` / `409` |

### Ví dụ test nhanh bằng PowerShell

```powershell
# 1. Xem danh sách sách
Invoke-RestMethod -Uri "http://localhost:5080/books" | Format-Table id, title, availableCopies, totalCopies

# 2. Xem chi tiết sách số 3 (chỉ có 1 bản khả dụng)
Invoke-RestMethod -Uri "http://localhost:5080/books/3"

# 3. Gửi yêu cầu đặt mượn (nhận 202 Accepted, trạng thái ban đầu Pending)
$res = Invoke-RestMethod -Method Post -Uri "http://localhost:5080/reservations" `
  -ContentType "application/json" `
  -Headers @{ "X-Correlation-Id" = "demo-001" } `
  -Body '{"bookId": 3, "userId": 1}'
$res

# 4. Tra cứu trạng thái sau ~1 giây (Worker đã xử lý thành Reserved)
Start-Sleep -Seconds 1
Invoke-RestMethod -Uri "http://localhost:5080/reservations/$($res.reservationId)"

# 5. Xác nhận nhận sách (Reserved -> Borrowed)
Invoke-RestMethod -Method Post -Uri "http://localhost:5080/reservations/$($res.reservationId)/borrow"

# 6. Xác nhận trả sách (Borrowed -> Returned, sách số 3 về lại 1/1 bản)
Invoke-RestMethod -Method Post -Uri "http://localhost:5080/reservations/$($res.reservationId)/return"

# 7. Xem danh sách sách đã đặt/mượn của User 1
Invoke-RestMethod -Uri "http://localhost:5080/users/1/reservations"
```

---

## 7. Kịch bản kiểm thử chịu lỗi (Fault Tolerance) và đồng thời (Concurrency)

### Kịch bản A: Worker tạm dừng — Hệ thống vẫn tiếp nhận và tự phục hồi

1. Dừng container `reservation-worker` (trong khi `db`, `rabbitmq`, `library-api` vẫn chạy):
   ```powershell
   docker compose stop reservation-worker
   ```
2. Gửi 1 yêu cầu đặt mượn qua `Library.Client` (chức năng 4) hoặc `POST /reservations` (ví dụ `bookId = 1, userId = 1`).
3. Quan sát kết quả:
   - API vẫn trả **`202 Accepted`** bình thường và lưu bản ghi trạng thái **`Pending`** trong SQL Server.
   - Mở RabbitMQ Management (`http://localhost:15672` -> tab **Queues** -> `reservation.requests`): thấy **1 message ở trạng thái Ready** nằm bền vững trong queue.
   - Gọi `GET /reservations/{id}`: trạng thái vẫn là **`Pending`**.
4. Khởi động lại Worker:
   ```powershell
   docker compose start reservation-worker
   docker compose logs -f reservation-worker
   ```
5. Quan sát kết quả phục hồi:
   - Worker tự kết nối RabbitMQ, đọc message đang tồn đọng, khóa dòng sách, cập nhật trạng thái thành **`Reserved`** (hoặc **`Rejected`** nếu hết sách) và gửi `ACK`.
   - Gọi lại `GET /reservations/{id}`: trạng thái đã chuyển sang **`Reserved`** và `AvailableCopies` giảm đúng 1 bản!

### Kịch bản B: Chống Race Condition khi đặt mượn đồng thời

1. Chọn sách số **3** (*Distributed Systems: Principles and Paradigms*, chỉ có **1/1** bản khả dụng).
2. Trong `Library.Client`, chọn chức năng **9** (*Demo đặt mượn đồng thời*), nhập `BookId = 3`, số lượng request song song = `5`.
3. Kết quả: đúng **1 yêu cầu** chuyển thành `Reserved`, **4 yêu cầu** còn lại bị `Rejected`, `AvailableCopies = 0/1` (không bao giờ bị âm hoặc cấp quá số bản thực có).

---

## 8. Tạo Repository GitHub và đẩy mã nguồn

Repository bài tập lớn được tách riêng trên tài khoản `Thanhtu278` với tên `DTC245200587-distributed-library`.

### Cách 1: Tạo repo trên web GitHub rồi push (không cần cài `gh`)
1. Truy cập `https://github.com/new` (đăng nhập tài khoản **Thanhtu278**).
2. Nhập **Repository name**: `DTC245200587-distributed-library`, chọn **Public**, **không** tích chọn khởi tạo README / `.gitignore` (vì đã có sẵn trong local).
3. Chạy các lệnh sau tại thư mục gốc dự án:
   ```powershell
   git branch -M main
   git remote add origin https://github.com/Thanhtu278/DTC245200587-distributed-library.git
   git push -u origin main
   ```

### Cách 2: Tạo nhanh bằng GitHub CLI (`gh`) (nếu máy đã cài và đăng nhập `gh auth login`)
```powershell
gh repo create Thanhtu278/DTC245200587-distributed-library --public --source=. --remote=origin --push
```

---

## 9. Tài liệu báo cáo

Xem bản nháp báo cáo đầy đủ (gồm phân tích yêu cầu, sơ đồ Mermaid, thiết kế CSDL, cơ chế REST/RabbitMQ, triển khai Docker và đánh giá) tại: [docs/REPORT.md](docs/REPORT.md).
