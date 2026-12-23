using System.Data;
using System.Text.Json.Serialization;
using Library.Api.Services;
using Library.Shared.Contracts;
using Library.Shared.Data;
using Library.Shared.Messaging;
using Library.Shared.Models;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff ";
    options.IncludeScopes = true;
    options.SingleLine = true;
});

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("LibraryDb");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Missing database connection string 'ConnectionStrings:LibraryDb'. Configure it via environment variables or appsettings.");
}

builder.Services.AddDbContext<LibraryDbContext>(options =>
    options.UseSqlServer(connectionString, sqlOptions =>
        sqlOptions.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(5), errorNumbersToAdd: null)));

builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<IReservationEventPublisher, RabbitMqReservationPublisher>();

var app = builder.Build();

// Initialize DB schema and seed sample data
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
    var startupLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
    await DbInitializer.InitializeAsync(db, startupLogger, seedSampleData: true);
}

app.MapOpenApi();

// Correlation ID & request flow logging middleware
app.Use(async (context, next) =>
{
    var correlationId = context.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(correlationId))
    {
        correlationId = Guid.NewGuid().ToString("N")[..12];
    }

    context.Items["CorrelationId"] = correlationId;
    context.Response.Headers["X-Correlation-Id"] = correlationId;

    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("HttpFlow");
    using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
    {
        logger.LogInformation(
            "[API] --> {Method} {Path}{Query}",
            context.Request.Method,
            context.Request.Path,
            context.Request.QueryString);

        await next();

        logger.LogInformation(
            "[API] <-- {Method} {Path} responded {StatusCode}",
            context.Request.Method,
            context.Request.Path,
            context.Response.StatusCode);
    }
});

// -------------------------------------------------------------------------
// Health check
// -------------------------------------------------------------------------
app.MapGet("/health", async (LibraryDbContext db, CancellationToken ct) =>
{
    var dbReachable = await db.Database.CanConnectAsync(ct);
    var payload = new
    {
        status = dbReachable ? "Healthy" : "Degraded",
        service = "Library.Api",
        database = dbReachable ? "Connected" : "Unreachable",
        timestampUtc = DateTime.UtcNow
    };

    return dbReachable
        ? Results.Ok(payload)
        : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
}).WithTags("Health");

// -------------------------------------------------------------------------
// Books endpoints
// -------------------------------------------------------------------------
app.MapGet("/books", async (string? search, LibraryDbContext db, CancellationToken ct) =>
{
    var query = db.Books.AsNoTracking();

    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(b =>
            b.Title.Contains(term) ||
            b.Author.Contains(term) ||
            b.Isbn.Contains(term) ||
            b.Category.Contains(term));
    }

    var books = await query
        .OrderBy(b => b.Id)
        .Select(b => new BookSummaryDto(
            b.Id,
            b.Isbn,
            b.Title,
            b.Author,
            b.Category,
            b.PublishedYear,
            b.TotalCopies,
            b.AvailableCopies))
        .ToListAsync(ct);

    return Results.Ok(books);
}).WithTags("Books");

app.MapGet("/books/{id:int}", async (int id, LibraryDbContext db, CancellationToken ct) =>
{
    var book = await db.Books
        .AsNoTracking()
        .Where(b => b.Id == id)
        .Select(b => new BookDetailDto(
            b.Id,
            b.Isbn,
            b.Title,
            b.Author,
            b.Category,
            b.PublishedYear,
            b.TotalCopies,
            b.AvailableCopies,
            b.Reservations.Count(r => r.Status == ReservationStatus.Reserved),
            b.Reservations.Count(r => r.Status == ReservationStatus.Borrowed),
            b.Reservations.Count(r => r.Status == ReservationStatus.Pending),
            b.CreatedAtUtc))
        .FirstOrDefaultAsync(ct);

    return book is null
        ? Results.NotFound(new { error = $"Không tìm thấy sách với ID = {id}." })
        : Results.Ok(book);
}).WithTags("Books");

// -------------------------------------------------------------------------
// Users endpoints
// -------------------------------------------------------------------------
app.MapGet("/users", async (LibraryDbContext db, CancellationToken ct) =>
{
    var users = await db.Users
        .AsNoTracking()
        .OrderBy(u => u.Id)
        .Select(u => new UserDto(u.Id, u.StudentCode, u.FullName, u.Email))
        .ToListAsync(ct);

    return Results.Ok(users);
}).WithTags("Users");

app.MapGet("/users/{userId:int}/reservations", async (
    int userId,
    string? status,
    LibraryDbContext db,
    CancellationToken ct) =>
{
    var userExists = await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId, ct);
    if (!userExists)
    {
        return Results.NotFound(new { error = $"Không tìm thấy người dùng với ID = {userId}." });
    }

    var query = db.Reservations
        .AsNoTracking()
        .Where(r => r.UserId == userId);

    if (!string.IsNullOrWhiteSpace(status))
    {
        if (!Enum.TryParse<ReservationStatus>(status, ignoreCase: true, out var parsedStatus))
        {
            return Results.BadRequest(new
            {
                error = $"Trạng thái '{status}' không hợp lệ. Giá trị hợp lệ: Pending, Reserved, Rejected, Borrowed, Returned."
            });
        }

        query = query.Where(r => r.Status == parsedStatus);
    }

    var reservations = await query
        .OrderByDescending(r => r.RequestedAtUtc)
        .Select(r => new ReservationDetailDto(
            r.Id,
            r.CorrelationId,
            r.BookId,
            r.Book.Title,
            r.Book.Isbn,
            r.UserId,
            r.User.StudentCode,
            r.User.FullName,
            r.Status,
            r.StatusReason,
            r.RequestedAtUtc,
            r.ProcessedAtUtc,
            r.BorrowedAtUtc,
            r.ReturnedAtUtc,
            r.UpdatedAtUtc))
        .ToListAsync(ct);

    return Results.Ok(reservations);
}).WithTags("Reservations");

// -------------------------------------------------------------------------
// Reservations endpoints
// -------------------------------------------------------------------------
app.MapPost("/reservations", async (
    CreateReservationRequest request,
    HttpContext httpContext,
    LibraryDbContext db,
    IReservationEventPublisher publisher,
    ILoggerFactory loggerFactory,
    CancellationToken ct) =>
{
    var logger = loggerFactory.CreateLogger("ReservationEndpoints");
    var correlationId = httpContext.Items["CorrelationId"]?.ToString() ?? Guid.NewGuid().ToString("N")[..12];

    if (request.BookId <= 0 || request.UserId <= 0)
    {
        return Results.BadRequest(new { error = "BookId và UserId phải là số nguyên dương." });
    }

    var bookExists = await db.Books.AsNoTracking().AnyAsync(b => b.Id == request.BookId, ct);
    if (!bookExists)
    {
        return Results.NotFound(new { error = $"Không tìm thấy sách với ID = {request.BookId}." });
    }

    var userExists = await db.Users.AsNoTracking().AnyAsync(u => u.Id == request.UserId, ct);
    if (!userExists)
    {
        return Results.NotFound(new { error = $"Không tìm thấy người dùng với ID = {request.UserId}." });
    }

    var now = DateTime.UtcNow;
    var reservation = new Reservation
    {
        Id = Guid.NewGuid(),
        CorrelationId = correlationId,
        BookId = request.BookId,
        UserId = request.UserId,
        Status = ReservationStatus.Pending,
        StatusReason = "Yêu cầu đã được tiếp nhận và đang chờ Reservation Worker xử lý.",
        RequestedAtUtc = now,
        UpdatedAtUtc = now
    };

    // Persist Pending record first so Worker is guaranteed to find it when consuming the message.
    db.Reservations.Add(reservation);
    await db.SaveChangesAsync(ct);

    logger.LogInformation(
        "[API -> DB] Saved Pending reservation | ReservationId={ReservationId} BookId={BookId} UserId={UserId} CorrelationId={CorrelationId}",
        reservation.Id,
        reservation.BookId,
        reservation.UserId,
        correlationId);

    var evt = new ReservationRequestedEvent(
        reservation.Id,
        reservation.BookId,
        reservation.UserId,
        correlationId,
        now);

    try
    {
        await publisher.PublishReservationRequestedAsync(evt, ct);
    }
    catch (Exception ex)
    {
        logger.LogError(
            ex,
            "[API -> RabbitMQ] Failed to publish ReservationRequestedEvent | ReservationId={ReservationId} CorrelationId={CorrelationId}",
            reservation.Id,
            correlationId);

        // Compensate: remove unqueued pending record so client can retry safely once RabbitMQ recovers.
        try
        {
            db.Reservations.Remove(reservation);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception cleanupEx)
        {
            logger.LogWarning(cleanupEx, "[API -> DB] Could not clean up unqueued reservation {ReservationId}", reservation.Id);
        }

        return Results.Problem(
            title: "Message broker unavailable",
            detail: "Không thể gửi yêu cầu đặt mượn tới RabbitMQ lúc này. Vui lòng thử lại sau.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var response = new ReservationAcceptedResponse(
        reservation.Id,
        correlationId,
        reservation.BookId,
        reservation.UserId,
        reservation.Status,
        reservation.RequestedAtUtc,
        "Yêu cầu đặt mượn đã được tiếp nhận (Pending) và đẩy vào hàng đợi xử lý bất đồng bộ.");

    return Results.Accepted($"/reservations/{reservation.Id}", response);
}).WithTags("Reservations");

app.MapGet("/reservations/{id:guid}", async (Guid id, LibraryDbContext db, CancellationToken ct) =>
{
    var reservation = await db.Reservations
        .AsNoTracking()
        .Where(r => r.Id == id)
        .Select(r => new ReservationDetailDto(
            r.Id,
            r.CorrelationId,
            r.BookId,
            r.Book.Title,
            r.Book.Isbn,
            r.UserId,
            r.User.StudentCode,
            r.User.FullName,
            r.Status,
            r.StatusReason,
            r.RequestedAtUtc,
            r.ProcessedAtUtc,
            r.BorrowedAtUtc,
            r.ReturnedAtUtc,
            r.UpdatedAtUtc))
        .FirstOrDefaultAsync(ct);

    return reservation is null
        ? Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt mượn với ID = {id}." })
        : Results.Ok(reservation);
}).WithTags("Reservations");

// Transition: Reserved -> Borrowed
app.MapPost("/reservations/{id:guid}/borrow", async (
    Guid id,
    LibraryDbContext db,
    ILoggerFactory loggerFactory,
    CancellationToken ct) =>
{
    var logger = loggerFactory.CreateLogger("ReservationEndpoints");
    var strategy = db.Database.CreateExecutionStrategy();

    return await strategy.ExecuteAsync(async () =>
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var reservation = await db.Reservations
            .FromSqlInterpolated($"SELECT * FROM [Reservations] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}")
            .SingleOrDefaultAsync(ct);

        if (reservation is null)
        {
            return Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt mượn với ID = {id}." });
        }

        if (reservation.Status != ReservationStatus.Reserved)
        {
            return Results.Conflict(new
            {
                error = $"Chỉ có thể chuyển sang Borrowed khi trạng thái hiện tại là Reserved. Trạng thái hiện tại: {reservation.Status}."
            });
        }

        var now = DateTime.UtcNow;
        reservation.Status = ReservationStatus.Borrowed;
        reservation.BorrowedAtUtc = now;
        reservation.UpdatedAtUtc = now;
        reservation.StatusReason = "Người dùng đã đến nhận sách tại thư viện.";

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        logger.LogInformation(
            "[API -> DB] Reservation transitioned Reserved -> Borrowed | ReservationId={ReservationId} BookId={BookId} UserId={UserId}",
            reservation.Id,
            reservation.BookId,
            reservation.UserId);

        var detail = await db.Reservations
            .AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => new ReservationDetailDto(
                r.Id,
                r.CorrelationId,
                r.BookId,
                r.Book.Title,
                r.Book.Isbn,
                r.UserId,
                r.User.StudentCode,
                r.User.FullName,
                r.Status,
                r.StatusReason,
                r.RequestedAtUtc,
                r.ProcessedAtUtc,
                r.BorrowedAtUtc,
                r.ReturnedAtUtc,
                r.UpdatedAtUtc))
            .SingleAsync(ct);

        return Results.Ok(detail);
    });
}).WithTags("Reservations");

// Transition: Borrowed -> Returned (restores AvailableCopies under row lock)
app.MapPost("/reservations/{id:guid}/return", async (
    Guid id,
    LibraryDbContext db,
    ILoggerFactory loggerFactory,
    CancellationToken ct) =>
{
    var logger = loggerFactory.CreateLogger("ReservationEndpoints");
    var strategy = db.Database.CreateExecutionStrategy();

    return await strategy.ExecuteAsync(async () =>
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var reservation = await db.Reservations
            .FromSqlInterpolated($"SELECT * FROM [Reservations] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}")
            .SingleOrDefaultAsync(ct);

        if (reservation is null)
        {
            return Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt mượn với ID = {id}." });
        }

        if (reservation.Status != ReservationStatus.Borrowed)
        {
            return Results.Conflict(new
            {
                error = $"Chỉ có thể trả sách khi trạng thái hiện tại là Borrowed. Trạng thái hiện tại: {reservation.Status}."
            });
        }

        var book = await db.Books
            .FromSqlInterpolated($"SELECT * FROM [Books] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {reservation.BookId}")
            .SingleAsync(ct);

        if (book.AvailableCopies < book.TotalCopies)
        {
            book.AvailableCopies += 1;
        }

        var now = DateTime.UtcNow;
        reservation.Status = ReservationStatus.Returned;
        reservation.ReturnedAtUtc = now;
        reservation.UpdatedAtUtc = now;
        reservation.StatusReason = "Người dùng đã trả sách. Bản sách đã khả dụng trở lại.";

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        logger.LogInformation(
            "[API -> DB] Reservation transitioned Borrowed -> Returned | ReservationId={ReservationId} BookId={BookId} AvailableCopies={Available}/{Total}",
            reservation.Id,
            book.Id,
            book.AvailableCopies,
            book.TotalCopies);

        var detail = await db.Reservations
            .AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => new ReservationDetailDto(
                r.Id,
                r.CorrelationId,
                r.BookId,
                r.Book.Title,
                r.Book.Isbn,
                r.UserId,
                r.User.StudentCode,
                r.User.FullName,
                r.Status,
                r.StatusReason,
                r.RequestedAtUtc,
                r.ProcessedAtUtc,
                r.BorrowedAtUtc,
                r.ReturnedAtUtc,
                r.UpdatedAtUtc))
            .SingleAsync(ct);

        return Results.Ok(detail);
    });
}).WithTags("Reservations");

app.Run();
