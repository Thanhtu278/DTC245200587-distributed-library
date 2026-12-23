using Library.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace Library.Shared.Data;

public sealed class LibraryDbContext(DbContextOptions<LibraryDbContext> options) : DbContext(options)
{
    public DbSet<Book> Books => Set<Book>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Reservation> Reservations => Set<Reservation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Book>(entity =>
        {
            entity.ToTable("Books", table =>
            {
                table.HasCheckConstraint("CK_Books_TotalCopies_NonNegative", "[TotalCopies] >= 0");
                table.HasCheckConstraint("CK_Books_AvailableCopies_Range", "[AvailableCopies] >= 0 AND [AvailableCopies] <= [TotalCopies]");
            });

            entity.HasKey(b => b.Id);
            entity.Property(b => b.Isbn).IsRequired().HasMaxLength(32);
            entity.Property(b => b.Title).IsRequired().HasMaxLength(200);
            entity.Property(b => b.Author).IsRequired().HasMaxLength(150);
            entity.Property(b => b.Category).IsRequired().HasMaxLength(100);
            entity.HasIndex(b => b.Isbn).IsUnique();
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.HasKey(u => u.Id);
            entity.Property(u => u.StudentCode).IsRequired().HasMaxLength(32);
            entity.Property(u => u.FullName).IsRequired().HasMaxLength(150);
            entity.Property(u => u.Email).IsRequired().HasMaxLength(150);
            entity.HasIndex(u => u.StudentCode).IsUnique();
            entity.HasIndex(u => u.Email).IsUnique();
        });

        modelBuilder.Entity<Reservation>(entity =>
        {
            entity.ToTable("Reservations");
            entity.HasKey(r => r.Id);
            entity.Property(r => r.CorrelationId).IsRequired().HasMaxLength(64);
            entity.Property(r => r.Status)
                .IsRequired()
                .HasConversion<string>()
                .HasMaxLength(32);
            entity.Property(r => r.StatusReason).HasMaxLength(500);

            entity.HasIndex(r => r.CorrelationId);
            entity.HasIndex(r => r.Status);
            entity.HasIndex(r => new { r.UserId, r.RequestedAtUtc });

            entity.HasOne(r => r.Book)
                .WithMany(b => b.Reservations)
                .HasForeignKey(r => r.BookId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(r => r.User)
                .WithMany(u => u.Reservations)
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
