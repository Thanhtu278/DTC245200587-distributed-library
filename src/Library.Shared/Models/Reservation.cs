namespace Library.Shared.Models;

public sealed class Reservation
{
    public Guid Id { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public int BookId { get; set; }
    public int UserId { get; set; }
    public ReservationStatus Status { get; set; } = ReservationStatus.Pending;
    public string? StatusReason { get; set; }
    public DateTime RequestedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAtUtc { get; set; }
    public DateTime? BorrowedAtUtc { get; set; }
    public DateTime? ReturnedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public Book Book { get; set; } = null!;
    public User User { get; set; } = null!;
}
