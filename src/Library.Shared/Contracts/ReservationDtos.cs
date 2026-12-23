using Library.Shared.Models;

namespace Library.Shared.Contracts;

public sealed record CreateReservationRequest(int BookId, int UserId);

public sealed record ReservationAcceptedResponse(
    Guid ReservationId,
    string CorrelationId,
    int BookId,
    int UserId,
    ReservationStatus Status,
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
    ReservationStatus Status,
    string? StatusReason,
    DateTime RequestedAtUtc,
    DateTime? ProcessedAtUtc,
    DateTime? BorrowedAtUtc,
    DateTime? ReturnedAtUtc,
    DateTime UpdatedAtUtc);
