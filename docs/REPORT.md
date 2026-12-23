# BÁO CÁO BÀI TẬP LỚN
## Học phần: Phát triển ứng dụng phân tán

- **Đề tài 20:** Hệ thống thư viện và đặt mượn sách phân tán
- **Sinh viên thực hiện:** Nguyễn Thanh Tú
- **Mã sinh viên:** `DTC245200587`
- **Mã nguồn GitHub:** `https://github.com/Thanhtu278/DTC245200587-distributed-library`
- **Công nghệ chính:** C#, .NET 10, ASP.NET Core Minimal API, Entity Framework Core 10, SQL Server 2022, RabbitMQ 4, Docker & Docker Compose

---

## Chương 1. Giới thiệu bài toán

### 1.1. Bối cảnh và vấn đề thực tế
Trong các hệ thống thư viện hiện đại có nhiều độc giả truy cập cùng lúc (đặc biệt vào đầu học kỳ hoặc mùa ôn thi), nhu cầu tra cứu đầu sách và gửi yêu cầu đặt mượn thường tăng đột biến. Nếu toàn bộ quá trình kiểm tra tồn kho bản sách, khóa bản ghi và cập nhật trạng thái đặt mượn đều xử lý **đồng bộ** trực tiếp trên một tiến trình Web API duy nhất:
1. Người dùng phải chờ lâu khi lượng yêu cầu cao hoặc cơ sở dữ liệu xảy ra tranh chấp khóa (lock contention).
2. Nếu xảy ra lỗi ở tầng xử lý nghiệp vụ giữ sách, toàn bộ yêu cầu từ người dùng bị thất bại tức thì thay vì được xếp hàng xử lý lại.
3. Khi nhiều người dùng đồng thời đặt mượn cuốn sách chỉ còn 1 bản duy nhất, hệ thống thiếu cơ chế đồng bộ hóa giao dịch dễ rơi vào lỗi **race condition** (cấp giữ vượt quá số bản thực có — overselling/overbooking).

### 1.2. Mục tiêu đề tài
Xây dựng **Hệ thống thư viện và đặt mượn sách phân tán** đáp ứng đầy đủ kiến trúc dịch vụ độc lập trên nền tảng **.NET 10**:
- Cho phép người dùng tra cứu danh sách sách, chi tiết sách và số bản đang khả dụng.
- Tiếp nhận yêu cầu đặt mượn nhanh qua REST API (`202 Accepted` với trạng thái `Pending`) và đẩy sang **RabbitMQ** để xử lý bất đồng bộ.
- Tách riêng **Reservation Worker** chuyên tiêu thụ thông điệp từ RabbitMQ, kiểm tra số bản khả dụng trong **giao dịch có khóa mức dòng (`UPDLOCK, ROWLOCK`)** nhằm loại bỏ hoàn toàn race condition, sau đó xác nhận (`Reserved`) hoặc từ chối (`Rejected`).
- Hỗ trợ đầy đủ vòng đời 5 trạng thái (`Pending`, `Reserved`, `Rejected`, `Borrowed`, `Returned`) và tra cứu lịch sử đặt/mượn của từng người dùng.
- Đảm bảo **khả năng chịu lỗi và tự phục hồi**: khi Worker tạm dừng, hệ thống vẫn nhận yêu cầu và giữ message an toàn trong hàng đợi bền vững; khi Worker khởi động lại sẽ tự động tiếp tục xử lý toàn bộ yêu cầu tồn đọng.
- Đóng gói hoàn chỉnh bằng **Docker** (mỗi service .NET có `Dockerfile` riêng) và vận hành thống nhất bằng `docker-compose.yml`.

---

## Chương 2. Phân tích yêu cầu

### 2.1. Yêu cầu chức năng
Đối chiếu yêu cầu của *Đề tài 20*, hệ thống đáp ứng đầy đủ 8 nhóm chức năng chính:

| STT | Chức năng | Thành phần thực hiện | Endpoint / Cơ chế |
| --- | --- | --- | --- |
| 1 | Tra cứu danh sách và chi tiết sách | `Library.Client` -> `Library.Api` -> `SQL Server` | `GET /books`, `GET /books/{id}` |
| 2 | Tra cứu số bản đang khả dụng | `Library.Api` -> `SQL Server` | Trả về `TotalCopies`, `AvailableCopies` và đếm theo trạng thái |
| 3 | Gửi yêu cầu đặt mượn sách | `Library.Client` -> `Library.Api` | `POST /reservations` (`202 Accepted`) |
| 4 | Đưa yêu cầu vào RabbitMQ để xử lý | `Library.Api` -> `RabbitMQ` | Publish `ReservationRequestedEvent` (persistent) |
| 5 | Worker kiểm tra số bản khả dụng và xác nhận/từ chối | `Reservation.Worker` <- `RabbitMQ` -> `SQL Server` | Consume với `autoAck: false`, transaction + `UPDLOCK, ROWLOCK` |
| 6 | Cập nhật vòng đời 5 trạng thái | `Library.Api` & `Reservation.Worker` | `Pending`, `Reserved`, `Rejected`, `Borrowed`, `Returned` |
| 7 | Tra cứu trạng thái yêu cầu đặt mượn | `Library.Client` -> `Library.Api` | `GET /reservations/{id}` (kèm polling ở Client) |
| 8 | Tra cứu danh sách sách đang mượn/đã đặt của người dùng | `Library.Client` -> `Library.Api` | `GET /users/{userId}/reservations` |

### 2.2. Yêu cầu phi chức năng
- **Tách biệt dịch vụ (Decoupling):** `Library.Api`, `Reservation.Worker` và `Library.Client` là các tiến trình độc lập; `Library.Client` chỉ giao tiếp qua REST HTTP, không phụ thuộc trực tiếp vào cơ sở dữ liệu hay RabbitMQ.
- **Tính nhất quán dữ liệu (Data Integrity):** Không bao giờ xảy ra `AvailableCopies < 0` hoặc `AvailableCopies > TotalCopies` kể cả khi có hàng chục yêu cầu đồng thời (đảm bảo ở cả tầng Transaction Locking và SQL `CHECK` constraint).
- **Khả năng chịu lỗi (Fault Tolerance):** Message được lưu bền vững (`durable` exchange/queue + `Persistent` delivery mode), sử dụng Manual `ACK`/`NACK` để không mất dữ liệu khi Worker gặp sự cố hoặc tạm dừng.
- **Tách cấu hình khỏi mã nguồn:** Toàn bộ connection string, thông tin xác thực RabbitMQ, cổng dịch vụ và URL API được nạp qua biến môi trường / `appsettings.json` / `.env` (kèm `.env.example`).
- **Khả năng quan sát (Observability):** Structured console logging có timestamp và `CorrelationId` xuyên suốt từ Client -> API -> RabbitMQ -> Worker -> Database.

---

## Chương 3. Kiến trúc hệ thống

### 3.1. Kiến trúc tổng thể

```mermaid
flowchart LR
    subgraph Host["May nguoi dung / Terminal"]
        Client["Library.Client (.NET 10 Console)"]
    end

    subgraph DockerNet["Docker Network: library-network"]
        Api["library-api (ASP.NET Core Minimal API :8080)"]
        MQ["rabbitmq (RabbitMQ 4 + Management :5672 / :15672)"]
        Worker["reservation-worker (.NET 10 BackgroundService)"]
        DB[("db (SQL Server 2022 :1433)")]
    end

    Client -->|"HTTP REST :5080 (+ X-Correlation-Id)"| Api
    Api -->|"EF Core (Save Pending / Query / Borrow / Return)"| DB
    Api -->|"AMQP Publish (library.events -> reservation.requests)"| MQ
    MQ -->|"AMQP Consume (Prefetch=1, Manual ACK/NACK)"| Worker
    Worker -->|"Transaction + UPDLOCK, ROWLOCK"| DB
```

### 3.2. Vai trò các thành phần trong solution
1. **`src/Library.Shared`** (Class Library): Chứa các thực thể miền (`Book`, `User`, `Reservation`, `ReservationStatus`), `LibraryDbContext`, bộ khởi tạo & seed dữ liệu mẫu (`DbInitializer`), DTOs dùng chung và hợp đồng thông điệp RabbitMQ (`ReservationRequestedEvent`, `RabbitMqOptions`).
2. **`src/Library.Api`** (ASP.NET Core Minimal API): Cung cấp giao diện REST cho Client, quản lý sinh/truyền `X-Correlation-Id`, lưu yêu cầu đặt mượn ở trạng thái `Pending`, phát sự kiện tới RabbitMQ và xử lý các thao tác chuyển trạng thái tại quầy (`borrow`, `return`).
3. **`src/Reservation.Worker`** (.NET Worker Service): Chạy nền độc lập, tự kết nối lại RabbitMQ nếu bị gián đoạn, tiêu thụ sự kiện đặt mượn từng thông điệp một (`prefetchCount = 1`), kiểm tra tính bất biến dữ liệu (idempotency), khóa dòng sách trong SQL Server và cập nhật kết quả `Reserved` / `Rejected`.
4. **`src/Library.Client`** (.NET Console App): Ứng dụng đầu cuối tương tác với người dùng qua menu tiếng Việt, hỗ trợ tra cứu, đặt mượn kèm polling trạng thái tự động, chuyển đổi trạng thái mượn/trả và công cụ demo gửi song song nhiều yêu cầu đặt mượn để kiểm chứng cơ chế chống race condition.

### 3.3. Sơ đồ tuần tự luồng đặt mượn bất đồng bộ

```mermaid
sequenceDiagram
    autonumber
    participant C as Library.Client
    participant A as Library.Api
    participant D as SQL Server
    participant Q as RabbitMQ
    participant W as Reservation.Worker

    C->>A: POST /reservations {bookId, userId} + X-Correlation-Id
    A->>D: Validate Book & User, INSERT Reservation (Status=Pending)
    D-->>A: Committed
    A->>Q: Publish ReservationRequestedEvent (Persistent, CorrelationId)
    Q-->>A: Enqueued in reservation.requests
    A-->>C: 202 Accepted {reservationId, correlationId, status: "Pending"}

    Q->>W: Deliver ReservationRequestedEvent (DeliveryTag)
    W->>D: BEGIN TRAN + SELECT Reservation & Book WITH (UPDLOCK, ROWLOCK)
    alt AvailableCopies > 0
        W->>D: AvailableCopies -= 1, Status = Reserved, COMMIT
    else AvailableCopies == 0
        W->>D: Status = Rejected, COMMIT
    end
    W->>Q: BasicAck (DeliveryTag)

    loop Polling trạng thái
        C->>A: GET /reservations/{reservationId}
        A->>D: SELECT Reservation
        D-->>A: Status = Reserved / Rejected
        A-->>C: 200 OK (ReservationDetailDto)
    end
```

### 3.4. Sơ đồ máy trạng thái đặt mượn (5 trạng thái)

```mermaid
stateDiagram-v2
    [*] --> Pending : POST /reservations (Library.Api)
    Pending --> Reserved : Worker xác nhận AvailableCopies > 0 (trừ 1 bản)
    Pending --> Rejected : Worker xác nhận AvailableCopies == 0
    Reserved --> Borrowed : POST /reservations/{id}/borrow (Nhận sách)
    Borrowed --> Returned : POST /reservations/{id}/return (Trả sách, hoàn +1 bản)
    Rejected --> [*]
    Returned --> [*]
```

---

## Chương 4. Thiết kế cơ sở dữ liệu và API

### 4.1. Sơ đồ quan hệ thực thể (ERD)

```mermaid
erDiagram
    BOOKS ||--o{ RESERVATIONS : "has"
    USERS ||--o{ RESERVATIONS : "makes"

    BOOKS {
        int Id PK
        nvarchar(32) Isbn UK
        nvarchar(200) Title
        nvarchar(150) Author
        nvarchar(100) Category
        int PublishedYear
        int TotalCopies
        int AvailableCopies
        datetime2 CreatedAtUtc
    }

    USERS {
        int Id PK
        nvarchar(32) StudentCode UK
        nvarchar(150) FullName
        nvarchar(150) Email UK
        datetime2 CreatedAtUtc
    }

    RESERVATIONS {
        uniqueidentifier Id PK
        nvarchar(64) CorrelationId
        int BookId FK
        int UserId FK
        nvarchar(32) Status
        nvarchar(500) StatusReason
        datetime2 RequestedAtUtc
        datetime2 ProcessedAtUtc
        datetime2 BorrowedAtUtc
        datetime2 ReturnedAtUtc
        datetime2 UpdatedAtUtc
    }
```

### 4.2. Ràng buộc toàn vẹn và tối ưu truy vấn
- Bảng `Books`:
  - `UNIQUE INDEX` trên `Isbn`.
  - `CHECK ([TotalCopies] >= 0)` và `CHECK ([AvailableCopies] >= 0 AND [AvailableCopies] <= [TotalCopies])` bảo vệ toàn vẹn ở mức CSDL.
- Bảng `Users`:
  - `UNIQUE INDEX` trên `StudentCode` và `Email`.
- Bảng `Reservations`:
  - `Status` lưu dạng chuỗi (`Pending`, `Reserved`, `Rejected`, `Borrowed`, `Returned`) giúp dễ quan sát trực tiếp trong SQL và JSON.
  - Index trên `CorrelationId`, `Status` và composite index `(UserId, RequestedAtUtc)` phục vụ tra cứu lịch sử người dùng nhanh chóng.
  - Khóa ngoại `BookId`, `UserId` dùng `DeleteBehavior.Restrict`.

### 4.3. Dữ liệu mẫu khởi tạo tự động (Seed Data)
`DbInitializer` tự động tạo schema và chèn dữ liệu mẫu (an toàn khi nhiều container khởi động đồng thời):
- **3 người dùng:** `DTC245200587` (Nguyễn Thanh Tú), `DTC245200101` (Trần Minh Quân), `DTC245200102` (Lê Thị Thu Hà).
- **6 đầu sách:** Bao gồm sách có nhiều bản (3-4 bản), sách chỉ còn đúng **1 bản** (*Distributed Systems: Principles and Paradigms*) để kiểm thử tranh chấp đồng thời, và sách **0 bản khả dụng** (*Domain-Driven Design*, gắn kèm 1 lượt `Borrowed` mẫu của User 2 để đảm bảo tổng số bản nhất quán toán học) nhằm kiểm thử ngay nhánh `Rejected`.

### 4.4. Đặc tả REST API

| Method | Đường dẫn | Tham số / Body | Mô tả & Mã trả về |
| --- | --- | --- | --- |
| `GET` | `/health` | Không | Kiểm tra tình trạng API & kết nối DB (`200 OK` / `503`) |
| `GET` | `/books` | `?search=` (tùy chọn) | Danh sách sách kèm `TotalCopies`, `AvailableCopies` (`200 OK`) |
| `GET` | `/books/{id}` | `id: int` | Chi tiết sách kèm thống kê `PendingCount`, `ReservedCount`, `BorrowedCount` (`200` / `404`) |
| `GET` | `/users` | Không | Danh sách người dùng mẫu (`200 OK`) |
| `POST` | `/reservations` | `{ "bookId": int, "userId": int }` | Lưu `Pending`, đẩy event vào RabbitMQ, trả `202 Accepted` kèm `reservationId`, `correlationId` |
| `GET` | `/reservations/{id}` | `id: Guid` | Tra cứu trạng thái chi tiết và mốc thời gian xử lý (`200` / `404`) |
| `GET` | `/users/{userId}/reservations` | `userId: int`, `?status=` (tùy chọn) | Danh sách sách đã đặt/đang mượn của người dùng (`200` / `400` / `404`) |
| `POST` | `/reservations/{id}/borrow` | `id: Guid` | Chuyển `Reserved` -> `Borrowed` trong transaction có khóa dòng (`200` / `404` / `409`) |
| `POST` | `/reservations/{id}/return` | `id: Guid` | Chuyển `Borrowed` -> `Returned` và cộng `+1` vào `AvailableCopies` (`200` / `404` / `409`) |

---

## Chương 5. Cơ chế giao tiếp phân tán và xử lý đồng thời

### 5.1. Giao tiếp đồng bộ (REST HTTP/JSON)
- `Library.Client` gọi các endpoint REST của `Library.Api` thông qua `HttpClient`.
- Các thao tác đọc (`GET`) và xác nhận trực tiếp tại quầy (`borrow`, `return`) phản hồi tức thì.
- Thao tác đặt mượn (`POST /reservations`) áp dụng mẫu **Asynchronous Request-Reply**: API ghi nhận trạng thái `Pending` vào DB trước, đẩy thông điệp sang RabbitMQ và trả ngay mã **`202 Accepted`** kèm header `Location: /reservations/{id}` và `X-Correlation-Id`. Việc ghi DB **trước khi** publish bảo đảm Worker luôn tìm thấy bản ghi khi nhận message. Nếu RabbitMQ không khả dụng tại thời điểm publish, API thực hiện bù trừ (xóa bản ghi chưa vào queue) và trả `503 Service Unavailable`.

### 5.2. Giao tiếp bất đồng bộ với RabbitMQ
- **Topology:**
  - Exchange: `library.events` (loại `Direct`, `durable: true`).
  - Queue: `reservation.requests` (`durable: true`).
  - Routing key: `reservation.requested`.
  - Cả Publisher (`Library.Api`) và Consumer (`Reservation.Worker`) đều khai báo Exchange + Queue + Binding một cách lũy đẳng (idempotent), đảm bảo ngay cả khi Worker chưa từng khởi chạy, hàng đợi vẫn tồn tại để giữ message không bị rơi mất.
- **Độ tin cậy thông điệp:**
  - `DeliveryMode = DeliveryModes.Persistent`: lưu thông điệp xuống đĩa.
  - `BasicQosAsync(prefetchSize: 0, prefetchCount: 1)`: phân phối công bằng, mỗi Worker xử lý tuần tự từng yêu cầu.
  - `autoAck: false`: chỉ gửi `BasicAckAsync` **sau khi** giao dịch SQL Server đã `Commit` thành công.
  - Phân loại lỗi khi xử lý:
    - **Lỗi định dạng JSON / payload hỏng (non-transient):** `BasicNackAsync(..., requeue: false)` để tránh vòng lặp vô hạn làm tắc nghẽn queue.
    - **Lỗi tạm thời (mất kết nối DB, timeout, deadlock):** chờ 1 giây rồi `BasicNackAsync(..., requeue: true)` để RabbitMQ phát lại khi DB phục hồi.
  - **Tự động kết nối lại:** `ReservationConsumerWorker` lắng nghe sự kiện `ConnectionShutdownAsync` / `ChannelShutdownAsync` và chạy vòng lặp kết nối lại mỗi 3 giây khi RabbitMQ khởi động lại.

### 5.3. Chống Race Condition và đảm bảo Idempotency
Trong `ReservationConsumerWorker.ProcessReservationAsync`:
1. Mở giao dịch SQL Server (`ReadCommitted`) bọc trong `CreateExecutionStrategy()`.
2. Khóa dòng yêu cầu đặt mượn:
   ```sql
   SELECT * FROM [Reservations] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = @ReservationId
   ```
   Kiểm tra `reservation.Status != ReservationStatus.Pending`: nếu đã xử lý trước đó (ví dụ Worker từng crash ngay sau khi commit nhưng trước khi gửi ACK nên message bị redeliver), bỏ qua cập nhật và gửi `ACK` (đảm bảo **Idempotent Consumer**).
3. Khóa mức dòng đối với đầu sách tương ứng:
   ```sql
   SELECT * FROM [Books] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = @BookId
   ```
   Khóa `UPDLOCK, ROWLOCK` ngăn mọi tiến trình song song khác (như một instance Worker thứ hai hoặc API `return`) đọc và ghi đè `AvailableCopies` cùng thời điểm. Tiến trình đến sau phải chờ giao dịch trước `Commit`, đọc đúng số lượng bản còn lại mới nhất, loại bỏ hoàn toàn hiện tượng *Lost Update*.
4. Trừ `AvailableCopies` (nếu `> 0`) và cập nhật trạng thái `Reserved` hoặc `Rejected`, sau đó `Commit`.

### 5.4. Theo dõi luồng xử lý bằng Correlation ID và Structured Logging
Mỗi yêu cầu đi qua middleware của `Library.Api` đều có `X-Correlation-Id`, được lưu vào cột `Reservations.CorrelationId`, gán vào thuộc tính AMQP `BasicProperties.CorrelationId` và đưa vào `ILogger.BeginScope(...)` của cả API và Worker. Nhờ vậy, khi chạy `docker compose logs -f library-api reservation-worker`, có thể truy vết trọn vẹn từng yêu cầu từ lúc Client gửi đến lúc Worker cập nhật DB và gửi ACK.

---

## Chương 6. Triển khai bằng Docker và Docker Compose

### 6.1. Multi-stage Dockerfile cho từng dịch vụ .NET 10
- **`src/Library.Api/Dockerfile`:** Dùng `mcr.microsoft.com/dotnet/sdk:10.0` ở stage `build` để restore & publish Release, copy kết quả sang image runtime tối gọn `mcr.microsoft.com/dotnet/aspnet:10.0`, chạy dưới quyền non-root `USER app` trên cổng `8080`.
- **`src/Reservation.Worker/Dockerfile`:** Tương tự, sử dụng runtime nhẹ hơn `mcr.microsoft.com/dotnet/runtime:10.0` (không cần ASP.NET Core runtime) và chạy với `USER app`.

### 6.2. Điều phối toàn hệ thống với `docker-compose.yml`
Toàn bộ 4 container chạy trên mạng riêng `library-network` (`bridge`) và giao tiếp qua **service name**:
- `db` (`mcr.microsoft.com/mssql/server:2022-latest`): gắn volume `sqlserver_data`, cấu hình `healthcheck` bằng `sqlcmd`.
- `rabbitmq` (`rabbitmq:4-management`): gắn volume `rabbitmq_data`, cấu hình `healthcheck` bằng `rabbitmq-diagnostics -q ping`.
- `library-api`: phụ thuộc `db` và `rabbitmq` ở trạng thái `service_healthy`, kết nối tới `Server=db,1433` và `RabbitMq__HostName=rabbitmq`, mở cổng `${LIBRARY_API_PORT:-5080}:8080`.
- `reservation-worker`: phụ thuộc `db` và `rabbitmq` ở trạng thái `service_healthy`, kết nối tới `Server=db,1433` và `RabbitMq__HostName=rabbitmq`.

---

## Chương 7. Kết quả thực hiện, kiểm thử và đánh giá

### 7.1. Các kịch bản đã kiểm thử

| Mã kịch bản | Nội dung kiểm thử | Kết quả mong đợi | Trạng thái |
| --- | --- | --- | --- |
| TC-01 | Khởi chạy `docker compose up --build` | Cả 4 container khởi chạy thành công, `db` và `rabbitmq` đạt `healthy`, dữ liệu mẫu tự động seed | Đạt |
| TC-02 | `GET /books` và `GET /books/{id}` | Trả về đủ 6 đầu sách mẫu và đúng `AvailableCopies / TotalCopies` | Đạt |
| TC-03 | Đặt mượn sách còn bản (`BookId=1`, `UserId=1`) | API trả `202 Accepted` (`Pending`); sau ~1s Worker cập nhật `Reserved`, `AvailableCopies` giảm từ `3` xuống `2` | Đạt |
| TC-04 | Đặt mượn sách hết bản (`BookId=4`, `AvailableCopies=0`) | API trả `202 Accepted` (`Pending`); Worker cập nhật `Rejected`, số bản giữ nguyên `0` | Đạt |
| TC-05 | Chuyển trạng thái `borrow` và `return` | `Reserved -> Borrowed` (giữ nguyên số bản); `Borrowed -> Returned` (cộng lại `+1` bản khả dụng); gọi sai trạng thái trả `409 Conflict` | Đạt |
| TC-06 | Tra cứu `GET /users/{userId}/reservations` | Liệt kê đúng toàn bộ lịch sử đặt/mượn của người dùng và lọc được theo `?status=` | Đạt |
| TC-07 | **Kiểm thử chịu lỗi:** `docker compose stop reservation-worker`, gửi `POST /reservations`, sau đó `docker compose start reservation-worker` | Khi Worker dừng, API vẫn nhận và lưu `Pending`, message tồn tại trong RabbitMQ (`Ready=1`); khi Worker bật lại, tự động xử lý thành `Reserved` và `ACK` | Đạt |
| TC-08 | **Kiểm thử đồng thời:** gửi 5 request song song cho `BookId=3` (`1/1` bản) | Đúng `1` yêu cầu `Reserved`, `4` yêu cầu `Rejected`, `AvailableCopies = 0/1` (không bị âm) | Đạt |

### 7.2. Hình ảnh minh chứng kết quả kiểm thử

#### 7.2.1. Hạ tầng Docker Compose và tra cứu danh sách sách

<p align="center">
  <img src="screenshots/image1.png" alt="Trạng thái 4 container Docker Compose" width="95%" />
</p>
<p align="center">
  <em>Hình 7.1: Trạng thái khởi chạy 4 container (<code>library-api</code>, <code>reservation-worker</code>, <code>library-rabbitmq</code> đạt <code>healthy</code>, <code>library-sqlserver</code> đạt <code>healthy</code>) qua lệnh <code>docker compose ps</code>.</em>
</p>

<p align="center">
  <img src="screenshots/image2.png" alt="Library.Client kết nối API và tra cứu danh sách sách" width="90%" />
</p>
<p align="center">
  <em>Hình 7.2: Ứng dụng <code>Library.Client</code> kiểm tra sức khỏe <code>GET /health</code> (<code>200 OK</code>, <code>database: Connected</code>) và tra cứu 6 đầu sách mẫu qua <code>GET /books</code>.</em>
</p>

#### 7.2.2. Vòng đời đặt mượn (5 trạng thái + lịch sử)

<table>
  <tr>
    <td align="center" width="50%">
      <img src="screenshots/image3.png" alt="Pending đến Reserved" width="100%" /><br/>
      <sub><b>(a) Pending &rarr; Reserved</b> (sách ID 1, đơn <code>89cb3df7-e47b-47eb-a366-0bfcb96c2f1c</code>, <code>cli-3339c67d</code>)</sub>
    </td>
    <td align="center" width="50%">
      <img src="screenshots/image6.png" alt="Reserved đến Borrowed" width="100%" /><br/>
      <sub><b>(b) Reserved &rarr; Borrowed</b> (chức năng 7 — xác nhận nhận sách, đơn <code>89cb3df7-e47b-47eb-a366-0bfcb96c2f1c</code>)</sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="screenshots/image7.png" alt="Borrowed đến Returned" width="100%" /><br/>
      <sub><b>(c) Borrowed &rarr; Returned</b> (chức năng 8 — xác nhận trả sách, hoàn lại bản khả dụng cho đơn <code>89cb3df7-e47b-47eb-a366-0bfcb96c2f1c</code>)</sub>
    </td>
    <td align="center" width="50%">
      <img src="screenshots/image4.png" alt="Pending đến Rejected sách ID 4" width="100%" /><br/>
      <sub><b>(d) Pending &rarr; Rejected</b> (sách ID 4 <em>Domain-Driven Design</em> 0/1 bản, đơn <code>c0f8bb31-6ed7-437a-9ae1-d0f5b1784c35</code>, <code>cli-c4439e0a</code>)</sub>
    </td>
  </tr>
</table>
<p align="center">
  <em>Hình 7.3: Minh chứng đầy đủ vòng đời 5 trạng thái đặt mượn (<code>Pending</code>, <code>Reserved</code>, <code>Borrowed</code>, <code>Returned</code> và <code>Rejected</code>).</em>
</p>

<p align="center">
  <img src="screenshots/image8.png" alt="Lịch sử đặt mượn của người dùng UserId=1" width="90%" />
</p>
<p align="center">
  <em>Hình 7.4: Tra cứu lịch sử đặt/mượn mục 6 của <code>UserId = 1</code> (<code>GET /users/1/reservations</code>), hiển thị đầy đủ <code>ReservationId</code> và <code>CorrelationId</code>: <code>89cb3df7-e47b-47eb-a366-0bfcb96c2f1c</code> (<code>cli-3339c67d</code>, <code>Returned</code>), <code>c0f8bb31-6ed7-437a-9ae1-d0f5b1784c35</code> (<code>cli-c4439e0a</code>, <code>Rejected</code>), <code>ac742fcd-7f2c-42d6-a97e-1bff8a9d6001</code> (<code>race-01-25a4ef</code>, <code>Reserved</code>) và <code>dc4c26e2-0366-4252-b521-b53223c6ff48</code> (<code>race-04-4eab51</code>, <code>Rejected</code>).</em>
</p>

#### 7.2.3. Log `CorrelationId` xuyên suốt

<p align="center">
  <img src="screenshots/image9.png" alt="Log docker compose truy vết đơn 89cb3df7-e47b-47eb-a366-0bfcb96c2f1c" width="98%" />
</p>
<p align="center">
  <em>Hình 7.5: Log truy vết từ <code>docker compose logs library-api reservation-worker | findstr /i "89cb3df7-e47b-47eb-a366-0bfcb96c2f1c"</code> cho đơn <code>89cb3df7-e47b-47eb-a366-0bfcb96c2f1c</code> (<code>CorrelationId = cli-3339c67d</code>): (1) <code>API -&gt; DB</code> lưu <code>Pending</code> lúc <code>15:26:39.954</code>; (2) <code>API -&gt; RabbitMQ</code> publish <code>ReservationRequestedEvent</code> vào exchange <code>library.events</code> / queue <code>reservation.requests</code> lúc <code>15:26:40.075</code>; (3) <code>Worker &lt;- RabbitMQ -&gt; DB</code> nhận message (<code>DeliveryTag=1</code>), cập nhật <code>ResultStatus=Reserved</code> (<code>RemainingCopies=2/3</code>) lúc <code>15:26:40.366</code> và gửi <code>ACK</code> lúc <code>15:26:40.368</code>; (4) <code>API -&gt; DB</code> xử lý <code>GET /reservations/...</code> (<code>200</code>), <code>POST .../borrow</code> (<code>Reserved -&gt; Borrowed</code> lúc <code>15:36:35.790</code>) và <code>POST .../return</code> (<code>Borrowed -&gt; Returned</code>, hoàn lại <code>AvailableCopies=3/3</code> lúc <code>15:37:17.144</code>).</em>
</p>

#### 7.2.4. Test chịu lỗi (Fault Tolerance)

<table>
  <tr>
    <td align="center" width="33.3%">
      <img src="screenshots/image10.png" alt="API trả 202 Accepted Pending khi dừng worker" width="100%" /><br/>
      <sub><b>(a)</b> Dừng <code>reservation-worker</code>: API vẫn trả <code>202 Accepted</code> / <code>Pending</code> cho đơn <code>de1f27bb-b80a-44d1-9791-ee5758aa1c61</code> (<code>cli-22210c38</code>)</sub>
    </td>
    <td align="center" width="33.3%">
      <img src="screenshots/image11.png" alt="RabbitMQ queue reservation.requests Ready = 1" width="100%" /><br/>
      <sub><b>(b)</b> RabbitMQ Management: queue bền vững <code>reservation.requests</code> lưu giữ <code>Ready = 1</code>, <code>Unacked = 0</code>, <code>Total = 1</code></sub>
    </td>
    <td align="center" width="33.3%">
      <img src="screenshots/image12.png" alt="Tra cứu mục 5 sau khi bật lại worker đã chuyển Reserved" width="100%" /><br/>
      <sub><b>(c)</b> Bật lại <code>reservation-worker</code> và tra cứu mục 5: đơn <code>de1f27bb-b80a-44d1-9791-ee5758aa1c61</code> tự chuyển <code>Reserved</code> (<code>15:49:16 &rarr; 15:53:31</code>)</sub>
    </td>
  </tr>
</table>
<p align="center">
  <em>Hình 7.6: Kiểm thử khả năng chịu lỗi và tự phục hồi khi <code>reservation-worker</code> tạm dừng rồi khởi động lại.</em>
</p>

#### 7.2.5. Kiểm thử đặt mượn đồng thời (chống Race Condition)

<p align="center">
  <img src="screenshots/image5.png" alt="Kiểm thử đặt mượn đồng thời sách ID 3" width="92%" />
</p>
<p align="center">
  <em>Hình 7.7: Kết quả chức năng 9 gửi 5 yêu cầu đặt mượn song song cho sách ID 3 (<em>Distributed Systems: Principles and Paradigms</em>, <code>1/1</code> bản): đúng <code>1</code> đơn <code>Reserved</code> (<code>ac742fcd-7f2c-42d6-a97e-1bff8a9d6001</code>), <code>4</code> đơn <code>Rejected</code>, <code>Pending = 0</code>, số bản còn lại <code>0/1</code> (không bị âm).</em>
</p>

### 7.3. Đánh giá ưu điểm và hạn chế
- **Ưu điểm:**
  - Kiến trúc phân tán rõ ràng, đúng đặc thù bài toán xử lý bất đồng bộ qua RabbitMQ.
  - Chống race condition chặt chẽ ở cả tầng giao dịch SQL Server (`UPDLOCK, ROWLOCK`) lẫn ràng buộc `CHECK`, đồng thời đảm bảo tính lũy đẳng (idempotent consumer).
  - Tách biệt hoàn toàn cấu hình môi trường, không lưu thông tin nhạy cảm trong mã nguồn, dễ tái triển khai chỉ bằng một lệnh `docker compose up --build`.
  - Hỗ trợ đầy đủ vòng đời 5 trạng thái và dễ dàng mở rộng ngang (scale nhiều instance `reservation-worker`).
- **Hạn chế và hướng phát triển mở rộng:**
  - Chưa tích hợp Dead-Letter Queue (DLQ) chuyên biệt và chính sách Exponential Backoff cho lỗi kéo dài.
  - Chưa có cơ chế hết hạn giữ sách tự động (TTL) nếu người dùng `Reserved` quá lâu mà không đến `Borrowed`.
  - Có thể mở rộng thêm xác thực/phân quyền (JWT cho độc giả và thủ thư), giám sát tập trung (OpenTelemetry + Prometheus/Grafana) và dịch vụ thông báo (Email/SignalR) khi yêu cầu chuyển trạng thái.
