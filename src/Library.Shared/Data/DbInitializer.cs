using Library.Shared.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Library.Shared.Data;

public static class DbInitializer
{
    public static async Task InitializeAsync(
        LibraryDbContext dbContext,
        ILogger logger,
        bool seedSampleData = true,
        CancellationToken cancellationToken = default)
    {
        const int maxAttempts = 20;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                logger.LogInformation("[DB] Ensuring database schema is ready (attempt {Attempt}/{MaxAttempts})...", attempt, maxAttempts);
                await dbContext.Database.EnsureCreatedAsync(cancellationToken);

                if (seedSampleData)
                {
                    await SeedIfEmptyAsync(dbContext, logger, cancellationToken);
                }

                logger.LogInformation("[DB] Database is ready.");
                return;
            }
            catch (SqlException ex) when (ex.Number is 1801 or 2714)
            {
                // Concurrent container startup created DB/table simultaneously.
                logger.LogWarning("[DB] Schema creation raced with another instance (SQL {ErrorNumber}). Verifying...", ex.Number);
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            catch (Exception ex) when (attempt < maxAttempts && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "[DB] Database not ready yet (attempt {Attempt}/{MaxAttempts}). Retrying in 2s...", attempt, maxAttempts);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }

        // Final attempt to surface any persistent error
        await dbContext.Database.EnsureCreatedAsync(cancellationToken);
        if (seedSampleData)
        {
            await SeedIfEmptyAsync(dbContext, logger, cancellationToken);
        }
    }

    private static async Task SeedIfEmptyAsync(
        LibraryDbContext dbContext,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var strategy = dbContext.Database.CreateExecutionStrategy();

        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                dbContext.ChangeTracker.Clear();

                if (await dbContext.Users.AnyAsync(cancellationToken) || await dbContext.Books.AnyAsync(cancellationToken))
                {
                    logger.LogInformation("[DB] Seed data already present. Skipping seeding.");
                    return;
                }

                var now = DateTime.UtcNow;

                var users = new List<User>
                {
                    new()
                    {
                        StudentCode = "DTC245200587",
                        FullName = "Ma Thị Thanh Tú",
                        Email = "dtc245200587@ictu.edu.vn",
                        CreatedAtUtc = now
                    },
                    new()
                    {
                        StudentCode = "DTC245200101",
                        FullName = "Trần Minh Quân",
                        Email = "dtc245200101@ictu.edu.vn",
                        CreatedAtUtc = now
                    },
                    new()
                    {
                        StudentCode = "DTC245200102",
                        FullName = "Lê Thị Thu Hà",
                        Email = "dtc245200102@ictu.edu.vn",
                        CreatedAtUtc = now
                    }
                };

                var books = new List<Book>
                {
                    new()
                    {
                        Isbn = "978-0134494166",
                        Title = "Clean Architecture",
                        Author = "Robert C. Martin",
                        Category = "Software Architecture",
                        PublishedYear = 2017,
                        TotalCopies = 3,
                        AvailableCopies = 3,
                        CreatedAtUtc = now
                    },
                    new()
                    {
                        Isbn = "978-1449373320",
                        Title = "Designing Data-Intensive Applications",
                        Author = "Martin Kleppmann",
                        Category = "Distributed Systems",
                        PublishedYear = 2017,
                        TotalCopies = 2,
                        AvailableCopies = 2,
                        CreatedAtUtc = now
                    },
                    new()
                    {
                        Isbn = "978-1543057386",
                        Title = "Distributed Systems: Principles and Paradigms",
                        Author = "Andrew S. Tanenbaum",
                        Category = "Distributed Systems",
                        PublishedYear = 2017,
                        TotalCopies = 1,
                        AvailableCopies = 1,
                        CreatedAtUtc = now
                    },
                    new()
                    {
                        Isbn = "978-0321125217",
                        Title = "Domain-Driven Design",
                        Author = "Eric Evans",
                        Category = "Software Design",
                        PublishedYear = 2003,
                        TotalCopies = 1,
                        AvailableCopies = 0,
                        CreatedAtUtc = now
                    },
                    new()
                    {
                        Isbn = "978-1633439429",
                        Title = "ASP.NET Core in Action",
                        Author = "Andrew Lock",
                        Category = ".NET Development",
                        PublishedYear = 2023,
                        TotalCopies = 4,
                        AvailableCopies = 4,
                        CreatedAtUtc = now
                    },
                    new()
                    {
                        Isbn = "978-1617291005",
                        Title = "RabbitMQ in Depth",
                        Author = "Gavin M. Roy",
                        Category = "Messaging Systems",
                        PublishedYear = 2017,
                        TotalCopies = 2,
                        AvailableCopies = 2,
                        CreatedAtUtc = now
                    }
                };

                await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);

                dbContext.Users.AddRange(users);
                dbContext.Books.AddRange(books);
                await dbContext.SaveChangesAsync(cancellationToken);

                // Seed 1 consistent Borrowed reservation for "Domain-Driven Design" (TotalCopies=1, AvailableCopies=0)
                var dddBook = books.Single(b => b.Isbn == "978-0321125217");
                var sampleBorrower = users.Single(u => u.StudentCode == "DTC245200101");

                dbContext.Reservations.Add(new Reservation
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                    CorrelationId = "seed-init-001",
                    BookId = dddBook.Id,
                    UserId = sampleBorrower.Id,
                    Status = ReservationStatus.Borrowed,
                    StatusReason = "Dữ liệu mẫu: người dùng đang mượn bản duy nhất của sách.",
                    RequestedAtUtc = now.AddDays(-2),
                    ProcessedAtUtc = now.AddDays(-2).AddSeconds(2),
                    BorrowedAtUtc = now.AddDays(-1),
                    UpdatedAtUtc = now.AddDays(-1)
                });

                await dbContext.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);

                logger.LogInformation("[DB] Seeded {UserCount} users, {BookCount} books, and 1 sample borrowed reservation.", users.Count, books.Count);
            });
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            dbContext.ChangeTracker.Clear();
            logger.LogWarning("[DB] Seed data already inserted by another instance.");
        }
    }
}
