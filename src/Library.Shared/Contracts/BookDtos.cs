namespace Library.Shared.Contracts;

public sealed record BookSummaryDto(
    int Id,
    string Isbn,
    string Title,
    string Author,
    string Category,
    int PublishedYear,
    int TotalCopies,
    int AvailableCopies);

public sealed record BookDetailDto(
    int Id,
    string Isbn,
    string Title,
    string Author,
    string Category,
    int PublishedYear,
    int TotalCopies,
    int AvailableCopies,
    int ReservedCount,
    int BorrowedCount,
    int PendingCount,
    DateTime CreatedAtUtc);

public sealed record UserDto(
    int Id,
    string StudentCode,
    string FullName,
    string Email);
