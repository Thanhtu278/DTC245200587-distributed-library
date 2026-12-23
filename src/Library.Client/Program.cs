using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Library.Client.Models;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

var jsonOptions = new JsonSerializerOptions
{
    PropertyNameCaseInsensitive = true
};

var baseUrl = ResolveApiBaseUrl(args);
using var http = new HttpClient
{
    BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
    Timeout = TimeSpan.FromSeconds(15)
};

Console.WriteLine("======================================================================");
Console.WriteLine("  HE THONG THU VIEN VA DAT MUON SACH PHAN TAN (DE TAI 20 - .NET 10)");
Console.WriteLine("======================================================================");
Console.WriteLine($"  Library API URL: {http.BaseAddress}");
await CheckHealthAsync(http);

while (true)
{
    PrintMenu();
    Console.Write("Chon chuc nang (0-9): ");
    var choice = Console.ReadLine()?.Trim();
    Console.WriteLine();

    try
    {
        switch (choice)
        {
            case "1":
                await ListBooksAsync(http, jsonOptions);
                break;
            case "2":
                await GetBookDetailAsync(http, jsonOptions);
                break;
            case "3":
                await ListUsersAsync(http, jsonOptions);
                break;
            case "4":
                await CreateAndTrackReservationAsync(http, jsonOptions);
                break;
            case "5":
                await GetReservationStatusAsync(http, jsonOptions);
                break;
            case "6":
                await ListUserReservationsAsync(http, jsonOptions);
                break;
            case "7":
                await TransitionReservationAsync(http, jsonOptions, "borrow", "XAC NHAN NHAN SACH (Reserved -> Borrowed)");
                break;
            case "8":
                await TransitionReservationAsync(http, jsonOptions, "return", "XAC NHAN TRA SACH (Borrowed -> Returned)");
                break;
            case "9":
                await RunConcurrentReservationDemoAsync(http, jsonOptions);
                break;
            case "0":
                Console.WriteLine("Tam biet!");
                return;
            default:
                Console.WriteLine("Lua chon khong hop le. Vui long chon tu 0 den 9.");
                break;
        }
    }
    catch (HttpRequestException ex)
    {
        Console.WriteLine($"[LOI KET NOI] Khong the goi Library API ({http.BaseAddress}): {ex.Message}");
    }
    catch (TaskCanceledException)
    {
        Console.WriteLine("[LOI TIMEOUT] Het thoi gian cho phan hoi tu Library API.");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[LOI] {ex.Message}");
    }

    Console.WriteLine();
}

static void PrintMenu()
{
    Console.WriteLine("----------------------------------------------------------------------");
    Console.WriteLine("  1. Xem danh sach sach                          (GET /books)");
    Console.WriteLine("  2. Xem chi tiet sach & so ban kha dung         (GET /books/{id})");
    Console.WriteLine("  3. Xem danh sach nguoi dung mau                (GET /users)");
    Console.WriteLine("  4. Gui yeu cau dat muon sach & theo doi        (POST /reservations)");
    Console.WriteLine("  5. Tra cuu trang thai yeu cau dat muon         (GET /reservations/{id})");
    Console.WriteLine("  6. Xem lich su dat/muon sach cua nguoi dung    (GET /users/{userId}/reservations)");
    Console.WriteLine("  7. Xac nhan nhan sach (Reserved -> Borrowed)   (POST /reservations/{id}/borrow)");
    Console.WriteLine("  8. Xac nhan tra sach  (Borrowed -> Returned)   (POST /reservations/{id}/return)");
    Console.WriteLine("  9. Demo dat muon dong thoi (kiem tra race condition / row lock)");
    Console.WriteLine("  0. Thoat");
    Console.WriteLine("----------------------------------------------------------------------");
}

static string ResolveApiBaseUrl(string[] cliArgs)
{
    for (var i = 0; i < cliArgs.Length - 1; i++)
    {
        if (cliArgs[i].Equals("--api", StringComparison.OrdinalIgnoreCase))
        {
            return cliArgs[i + 1];
        }
    }

    var envUrl = Environment.GetEnvironmentVariable("LIBRARY_API_BASE_URL");
    if (!string.IsNullOrWhiteSpace(envUrl))
    {
        return envUrl;
    }

    var configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
    if (File.Exists(configPath))
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            if (doc.RootElement.TryGetProperty("Api", out var apiSection) &&
                apiSection.TryGetProperty("BaseUrl", out var baseUrlProp))
            {
                var configuredUrl = baseUrlProp.GetString();
                if (!string.IsNullOrWhiteSpace(configuredUrl))
                {
                    return configuredUrl;
                }
            }
        }
        catch
        {
            // Fallback to default URL if appsettings.json is malformed
        }
    }

    return "http://localhost:5080";
}

static async Task CheckHealthAsync(HttpClient http)
{
    try
    {
        var resp = await http.GetAsync("health");
        var body = await resp.Content.ReadAsStringAsync();
        Console.WriteLine($"  Trang thai API : {(int)resp.StatusCode} {resp.ReasonPhrase}");
        Console.WriteLine($"  Chi tiet       : {body}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  [CANH BAO] Chua ket noi duoc toi Library API: {ex.Message}");
        Console.WriteLine("  Hay dam bao he thong da khoi chay (vd: docker compose up --build).");
    }
}

static async Task ListBooksAsync(HttpClient http, JsonSerializerOptions jsonOptions)
{
    Console.Write("Nhap tu khoa tim kiem (bo trong de xem tat ca): ");
    var search = Console.ReadLine()?.Trim();
    var endpoint = string.IsNullOrWhiteSpace(search)
        ? "books"
        : $"books?search={Uri.EscapeDataString(search)}";

    var books = await http.GetFromJsonAsync<List<BookSummaryDto>>(endpoint, jsonOptions);
    if (books is null || books.Count == 0)
    {
        Console.WriteLine("Khong co sach nao phu hop.");
        return;
    }

    Console.WriteLine($"{"ID",-4} {"KhaDung",-10} {"Nam",-6} {"Tieu de",-44} {"Tac gia",-24}");
    Console.WriteLine(new string('-', 92));
    foreach (var b in books)
    {
        var title = b.Title.Length > 42 ? b.Title[..39] + "..." : b.Title;
        var author = b.Author.Length > 22 ? b.Author[..19] + "..." : b.Author;
        Console.WriteLine($"{b.Id,-4} {$"{b.AvailableCopies}/{b.TotalCopies}",-10} {b.PublishedYear,-6} {title,-44} {author,-24}");
    }
}

static async Task GetBookDetailAsync(HttpClient http, JsonSerializerOptions jsonOptions)
{
    var bookId = ReadPositiveInt("Nhap Book ID: ");
    if (bookId is null) return;

    var response = await http.GetAsync($"books/{bookId}");
    if (!response.IsSuccessStatusCode)
    {
        await PrintErrorAsync(response);
        return;
    }

    var book = await response.Content.ReadFromJsonAsync<BookDetailDto>(jsonOptions);
    if (book is null) return;

    Console.WriteLine($"ID             : {book.Id}");
    Console.WriteLine($"ISBN           : {book.Isbn}");
    Console.WriteLine($"Tieu de        : {book.Title}");
    Console.WriteLine($"Tac gia        : {book.Author}");
    Console.WriteLine($"The loai       : {book.Category}");
    Console.WriteLine($"Nam xuat ban   : {book.PublishedYear}");
    Console.WriteLine($"Tong so ban    : {book.TotalCopies}");
    Console.WriteLine($"Dang kha dung  : {book.AvailableCopies}");
    Console.WriteLine($"Dang Pending   : {book.PendingCount}");
    Console.WriteLine($"Dang Reserved  : {book.ReservedCount}");
    Console.WriteLine($"Dang Borrowed  : {book.BorrowedCount}");
}

static async Task ListUsersAsync(HttpClient http, JsonSerializerOptions jsonOptions)
{
    var users = await http.GetFromJsonAsync<List<UserDto>>("users", jsonOptions);
    if (users is null || users.Count == 0)
    {
        Console.WriteLine("Chua co nguoi dung nao.");
        return;
    }

    Console.WriteLine($"{"ID",-4} {"Ma SV",-16} {"Ho ten",-28} {"Email",-30}");
    Console.WriteLine(new string('-', 82));
    foreach (var u in users)
    {
        Console.WriteLine($"{u.Id,-4} {u.StudentCode,-16} {u.FullName,-28} {u.Email,-30}");
    }
}

static async Task CreateAndTrackReservationAsync(HttpClient http, JsonSerializerOptions jsonOptions)
{
    var userId = ReadPositiveInt("Nhap User ID (vd: 1): ");
    if (userId is null) return;

    var bookId = ReadPositiveInt("Nhap Book ID (vd: 1): ");
    if (bookId is null) return;

    var correlationId = $"cli-{Guid.NewGuid().ToString("N")[..8]}";
    using var reqMessage = new HttpRequestMessage(HttpMethod.Post, "reservations")
    {
        Content = JsonContent.Create(new CreateReservationRequest(bookId.Value, userId.Value))
    };
    reqMessage.Headers.Add("X-Correlation-Id", correlationId);

    var response = await http.SendAsync(reqMessage);
    if (!response.IsSuccessStatusCode)
    {
        await PrintErrorAsync(response);
        return;
    }

    var accepted = await response.Content.ReadFromJsonAsync<ReservationAcceptedResponse>(jsonOptions);
    if (accepted is null) return;

    Console.WriteLine($"[{(int)response.StatusCode} {response.ReasonPhrase}] API da tiep nhan yeu cau dat muon!");
    Console.WriteLine($"  ReservationId : {accepted.ReservationId}");
    Console.WriteLine($"  CorrelationId : {accepted.CorrelationId}");
    Console.WriteLine($"  Trang thai    : {accepted.Status}");
    Console.WriteLine($"  Thong bao     : {accepted.Message}");

    Console.Write("\nTu dong theo doi trang thai xu ly cua Worker? (Y/n): ");
    var pollChoice = Console.ReadLine()?.Trim();
    if (pollChoice?.Equals("n", StringComparison.OrdinalIgnoreCase) == true)
    {
        return;
    }

    Console.WriteLine("Dang polling GET /reservations/{id} moi 1 giay (toi da 10 lan)...");
    for (var attempt = 1; attempt <= 10; attempt++)
    {
        await Task.Delay(TimeSpan.FromSeconds(1));
        var detail = await http.GetFromJsonAsync<ReservationDetailDto>($"reservations/{accepted.ReservationId}", jsonOptions);
        if (detail is null) break;

        Console.WriteLine($"  [Lan {attempt,2}] Status = {detail.Status} | {detail.StatusReason}");
        if (!detail.Status.Equals("Pending", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("\nKet qua cuoi cung:");
            PrintReservationDetail(detail);
            return;
        }
    }

    Console.WriteLine("\nYeu cau van dang o trang thai Pending (co the Reservation.Worker dang dung).");
    Console.WriteLine($"Ban co the dung chuc nang 5 voi ID '{accepted.ReservationId}' sau khi bat lai Worker.");
}

static async Task GetReservationStatusAsync(HttpClient http, JsonSerializerOptions jsonOptions)
{
    Console.Write("Nhap Reservation ID (GUID): ");
    var raw = Console.ReadLine()?.Trim();
    if (!Guid.TryParse(raw, out var reservationId))
    {
        Console.WriteLine("Reservation ID khong dung dinh dang GUID.");
        return;
    }

    var response = await http.GetAsync($"reservations/{reservationId}");
    if (!response.IsSuccessStatusCode)
    {
        await PrintErrorAsync(response);
        return;
    }

    var detail = await response.Content.ReadFromJsonAsync<ReservationDetailDto>(jsonOptions);
    if (detail is not null)
    {
        PrintReservationDetail(detail);
    }
}

static async Task ListUserReservationsAsync(HttpClient http, JsonSerializerOptions jsonOptions)
{
    var userId = ReadPositiveInt("Nhap User ID (vd: 1): ");
    if (userId is null) return;

    Console.Write("Loc theo trang thai (Pending/Reserved/Rejected/Borrowed/Returned, bo trong = tat ca): ");
    var status = Console.ReadLine()?.Trim();
    var endpoint = string.IsNullOrWhiteSpace(status)
        ? $"users/{userId}/reservations"
        : $"users/{userId}/reservations?status={Uri.EscapeDataString(status)}";

    var response = await http.GetAsync(endpoint);
    if (!response.IsSuccessStatusCode)
    {
        await PrintErrorAsync(response);
        return;
    }

    var list = await response.Content.ReadFromJsonAsync<List<ReservationDetailDto>>(jsonOptions);
    if (list is null || list.Count == 0)
    {
        Console.WriteLine("Nguoi dung chua co yeu cau dat/muon nao.");
        return;
    }

    Console.WriteLine($"{"ReservationId",-38} {"Status",-10} {"Book",-34} {"CorrelationId",-14}");
    Console.WriteLine(new string('-', 100));
    foreach (var r in list)
    {
        var title = r.BookTitle.Length > 32 ? r.BookTitle[..29] + "..." : r.BookTitle;
        Console.WriteLine($"{r.Id,-38} {r.Status,-10} {title,-34} {r.CorrelationId,-14}");
    }
}

static async Task TransitionReservationAsync(
    HttpClient http,
    JsonSerializerOptions jsonOptions,
    string action,
    string heading)
{
    Console.WriteLine($"--- {heading} ---");
    Console.Write("Nhap Reservation ID (GUID): ");
    var raw = Console.ReadLine()?.Trim();
    if (!Guid.TryParse(raw, out var reservationId))
    {
        Console.WriteLine("Reservation ID khong dung dinh dang GUID.");
        return;
    }

    var response = await http.PostAsync($"reservations/{reservationId}/{action}", content: null);
    if (!response.IsSuccessStatusCode)
    {
        await PrintErrorAsync(response);
        return;
    }

    var detail = await response.Content.ReadFromJsonAsync<ReservationDetailDto>(jsonOptions);
    if (detail is not null)
    {
        Console.WriteLine("Cap nhat trang thai thanh cong!");
        PrintReservationDetail(detail);
    }
}

static async Task RunConcurrentReservationDemoAsync(HttpClient http, JsonSerializerOptions jsonOptions)
{
    Console.WriteLine("--- DEMO DAT MUON DONG THOI (KIEM CHUNG LOCK CHONG RACE CONDITION) ---");
    var bookId = ReadPositiveInt("Nhap Book ID muon test (goi y: Book 3 chi co 1 ban): ");
    if (bookId is null) return;

    var count = ReadPositiveInt("Nhap so luong yeu cau gui song song (vd: 5): ");
    if (count is null) return;

    var bookBefore = await http.GetFromJsonAsync<BookDetailDto>($"books/{bookId}", jsonOptions);
    if (bookBefore is not null)
    {
        Console.WriteLine($"Truoc khi gui: '{bookBefore.Title}' co {bookBefore.AvailableCopies}/{bookBefore.TotalCopies} ban kha dung.");
    }

    var tasks = Enumerable.Range(1, count.Value).Select(async i =>
    {
        var userId = ((i - 1) % 3) + 1;
        var correlationId = $"race-{i:D2}-{Guid.NewGuid().ToString("N")[..6]}";
        using var req = new HttpRequestMessage(HttpMethod.Post, "reservations")
        {
            Content = JsonContent.Create(new CreateReservationRequest(bookId.Value, userId))
        };
        req.Headers.Add("X-Correlation-Id", correlationId);

        var resp = await http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            return (Accepted: (ReservationAcceptedResponse?)null, Error: $"{(int)resp.StatusCode} {await resp.Content.ReadAsStringAsync()}");
        }

        var accepted = await resp.Content.ReadFromJsonAsync<ReservationAcceptedResponse>(jsonOptions);
        return (Accepted: accepted, Error: (string?)null);
    });

    var results = await Task.WhenAll(tasks);
    var reservationIds = new List<Guid>();
    foreach (var r in results)
    {
        if (r.Accepted is not null)
        {
            reservationIds.Add(r.Accepted.ReservationId);
            Console.WriteLine($"  -> Accepted: {r.Accepted.ReservationId} (User {r.Accepted.UserId}, Corr={r.Accepted.CorrelationId})");
        }
        else
        {
            Console.WriteLine($"  -> Failed: {r.Error}");
        }
    }

    Console.WriteLine("\nDang cho Worker xu ly tat ca message trong RabbitMQ...");
    await Task.Delay(TimeSpan.FromSeconds(3));

    var reservedCount = 0;
    var rejectedCount = 0;
    var pendingCount = 0;

    foreach (var id in reservationIds)
    {
        var detail = await http.GetFromJsonAsync<ReservationDetailDto>($"reservations/{id}", jsonOptions);
        if (detail is null) continue;

        Console.WriteLine($"  {detail.Id} | User={detail.UserId} | Status={detail.Status,-8} | {detail.StatusReason}");
        if (detail.Status.Equals("Reserved", StringComparison.OrdinalIgnoreCase)) reservedCount++;
        else if (detail.Status.Equals("Rejected", StringComparison.OrdinalIgnoreCase)) rejectedCount++;
        else if (detail.Status.Equals("Pending", StringComparison.OrdinalIgnoreCase)) pendingCount++;
    }

    var bookAfter = await http.GetFromJsonAsync<BookDetailDto>($"books/{bookId}", jsonOptions);
    Console.WriteLine($"\nTong ket: Reserved={reservedCount}, Rejected={rejectedCount}, Pending={pendingCount}");
    if (bookAfter is not null)
    {
        Console.WriteLine($"Sau khi xu ly: '{bookAfter.Title}' con {bookAfter.AvailableCopies}/{bookAfter.TotalCopies} ban kha dung (khong bao gio am!).");
    }
}

static void PrintReservationDetail(ReservationDetailDto d)
{
    Console.WriteLine($"  ReservationId : {d.Id}");
    Console.WriteLine($"  CorrelationId : {d.CorrelationId}");
    Console.WriteLine($"  Sach          : [{d.BookId}] {d.BookTitle} (ISBN: {d.BookIsbn})");
    Console.WriteLine($"  Nguoi dung    : [{d.UserId}] {d.UserStudentCode} - {d.UserFullName}");
    Console.WriteLine($"  Trang thai    : {d.Status}");
    Console.WriteLine($"  Ly do         : {d.StatusReason}");
    Console.WriteLine($"  Requested UTC : {d.RequestedAtUtc:yyyy-MM-dd HH:mm:ss}");
    if (d.ProcessedAtUtc.HasValue) Console.WriteLine($"  Processed UTC : {d.ProcessedAtUtc:yyyy-MM-dd HH:mm:ss}");
    if (d.BorrowedAtUtc.HasValue) Console.WriteLine($"  Borrowed UTC  : {d.BorrowedAtUtc:yyyy-MM-dd HH:mm:ss}");
    if (d.ReturnedAtUtc.HasValue) Console.WriteLine($"  Returned UTC  : {d.ReturnedAtUtc:yyyy-MM-dd HH:mm:ss}");
}

static int? ReadPositiveInt(string prompt)
{
    Console.Write(prompt);
    var input = Console.ReadLine()?.Trim();
    if (!int.TryParse(input, out var value) || value <= 0)
    {
        Console.WriteLine("Gia tri khong hop le. Vui long nhap so nguyen duong.");
        return null;
    }

    return value;
}

static async Task PrintErrorAsync(HttpResponseMessage response)
{
    var body = await response.Content.ReadAsStringAsync();
    Console.WriteLine($"[LOI HTTP {(int)response.StatusCode} {response.ReasonPhrase}] {body}");
}
