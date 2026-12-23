namespace Library.Shared.Contracts;

public sealed record ReservationRequestedEvent(
    Guid ReservationId,
    int BookId,
    int UserId,
    string CorrelationId,
    DateTime RequestedAtUtc);
