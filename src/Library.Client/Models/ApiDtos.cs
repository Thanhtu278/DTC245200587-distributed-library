namespace Library.Client.Models;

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

public sealed record CreateReservationRequest(int BookId, int UserId);

public sealed record ReservationAcceptedResponse(
    Guid ReservationId,
    string CorrelationId,
    int BookId,
    int UserId,
    string Status,
    DateTime RequestedAtUtc,
    string Message);

public sealed record ReservationDetailDto(
    Guid Id,
    string CorrelationId,
    int BookId,
    string BookTitle,
    string BookIsbn,
    int UserId,
    string UserStudentCode,
    string UserFullName,
    string Status,
    string? StatusReason,
    DateTime RequestedAtUtc,
    DateTime? ProcessedAtUtc,
    DateTime? BorrowedAtUtc,
    DateTime? ReturnedAtUtc,
    DateTime UpdatedAtUtc);
