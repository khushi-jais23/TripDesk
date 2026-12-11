using Microsoft.EntityFrameworkCore;
using TripDesk.Api.Common;
using TripDesk.Api.Contracts;
using TripDesk.Api.Data;
using TripDesk.Api.Domain;
using TripDesk.Api.Logging;

namespace TripDesk.Api.Services;

/// <summary>Read models and actions for sales, customer service and operations staff.</summary>
public class CrmService(AppDbContext db, BookingService bookings, ISupplierLogStore logs)
{
    public async Task<PagedResult<BookingSummaryDto>> ListBookingsAsync(string? status, string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 5, 100);

        var q = db.Bookings.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<BookingStatus>(status, true, out var st))
            q = q.Where(b => b.Status == st);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            q = q.Where(b => EF.Functions.Like(b.Reference, s) || EF.Functions.Like(b.ContactEmail, s) ||
                             EF.Functions.Like(b.User.FullName, s) || (b.SupplierPnr != null && EF.Functions.Like(b.SupplierPnr, s)));
        }

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(b => b.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(b => new BookingSummaryDto(
                b.Id, b.Reference, b.Status, b.Origin, b.Destination, b.DepartureUtc, b.ArrivalUtc,
                b.Airline, b.FlightNumber, b.Passengers.Count, b.TotalAmount, b.Currency, b.SupplierPnr,
                b.User.FullName, b.ContactEmail, b.CreatedAt))
            .ToListAsync(ct);

        return new PagedResult<BookingSummaryDto>(items, page, pageSize, total);
    }

    public async Task<BookingDetailDto> GetBookingAsync(int id, CancellationToken ct)
    {
        var b = await bookings.Full().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw AppException.NotFound("Booking");
        var supplierLogs = await logs.GetByCorrelationAsync(b.Reference, ct);
        return BookingService.ToDetail(b, staff: true, supplierLogs);
    }

    public async Task<NoteDto> AddNoteAsync(int bookingId, int authorId, string authorName, string text, CancellationToken ct)
    {
        if (!await db.Bookings.AnyAsync(b => b.Id == bookingId, ct)) throw AppException.NotFound("Booking");
        var note = new BookingNote { BookingId = bookingId, AuthorId = authorId, AuthorName = authorName, Text = text.Trim() };
        db.BookingNotes.Add(note);
        await db.SaveChangesAsync(ct);
        return new NoteDto(note.Id, note.AuthorName, note.Text, note.CreatedAt);
    }

    public async Task<IReadOnlyList<CustomerDto>> ListCustomersAsync(string? search, CancellationToken ct)
    {
        var q = db.Users.AsNoTracking().Where(u => u.Role == Roles.Customer);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            q = q.Where(u => EF.Functions.Like(u.FullName, s) || EF.Functions.Like(u.Email, s));
        }
        var users = await q.OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.FullName, u.Email, u.Phone, u.CreatedAt, Bookings = u.Bookings.Count })
            .ToListAsync(ct);

        // Summed in memory: SQLite can't SUM decimals in SQL.
        var paid = (await db.Payments.AsNoTracking().Where(p => p.Status == PaymentStatus.Succeeded)
                .Select(p => new { p.Booking.UserId, p.Amount }).ToListAsync(ct))
            .GroupBy(p => p.UserId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        return users.Select(u => new CustomerDto(u.Id, u.FullName, u.Email, u.Phone, u.Bookings, paid.GetValueOrDefault(u.Id), u.CreatedAt)).ToList();
    }

    public async Task<DashboardDto> DashboardAsync(CancellationToken ct)
    {
        var byStatus = (await db.Bookings.GroupBy(b => b.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
            .ToDictionary(x => x.Key.ToString(), x => x.Count);
        var revenue = (await db.Payments.Where(p => p.Status == PaymentStatus.Succeeded).Select(p => p.Amount).ToListAsync(ct)).Sum();
        var recent = await ListBookingsAsync(null, null, 1, 5, ct);

        return new DashboardDto(byStatus.Values.Sum(), byStatus, revenue,
            byStatus.GetValueOrDefault(nameof(BookingStatus.NeedsAttention)), recent.Items);
    }
}
