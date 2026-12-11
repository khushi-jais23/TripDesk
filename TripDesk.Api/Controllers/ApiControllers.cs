using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TripDesk.Api.Auth;
using TripDesk.Api.Common;
using TripDesk.Api.Contracts;
using TripDesk.Api.Data;
using TripDesk.Api.Domain;
using TripDesk.Api.Services;

namespace TripDesk.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(AuthService auth) : ControllerBase
{
    [HttpPost("register")]
    public Task<AuthResponse> Register(RegisterRequest req, CancellationToken ct) => auth.RegisterAsync(req, ct);

    [HttpPost("login")]
    public Task<AuthResponse> Login(LoginRequest req, CancellationToken ct) => auth.LoginAsync(req, ct);
}

[ApiController]
[Route("api/flights")]
public class FlightsController(SearchService search) : ControllerBase
{
    /// <summary>Search flights. Example: /api/flights/search?from=DEL&amp;to=BOM&amp;date=2027-01-15&amp;passengers=1</summary>
    [HttpGet("search")]
    public Task<FlightSearchResult> Search([FromQuery] FlightSearchQuery query, CancellationToken ct) =>
        search.SearchAsync(query, HttpContext.TraceIdentifier, ct);
}

[ApiController]
[Authorize]
[Route("api/bookings")]
public class BookingsController(BookingService bookings, PaymentService payments) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<BookingDetailDto>> Create(
        CreateBookingRequest req, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        var (booking, created) = await bookings.CreateAsync(User.GetUserId(), req, idempotencyKey, User.Actor(), ct);
        return created ? CreatedAtAction(nameof(Get), new { id = booking.Summary.Id }, booking) : Ok(booking);
    }

    [HttpGet]
    public Task<IReadOnlyList<BookingSummaryDto>> Mine(CancellationToken ct) => bookings.ListForUserAsync(User.GetUserId(), ct);

    [HttpGet("{id:int}")]
    public Task<BookingDetailDto> Get(int id, CancellationToken ct) => bookings.GetForUserAsync(id, User.GetUserId(), ct);

    [HttpPost("{id:int}/payments")]
    public Task<StartPaymentResponse> Pay(int id, CancellationToken ct) => payments.StartAsync(id, User.GetUserId(), User.Actor(), ct);

    [HttpPost("{id:int}/cancel")]
    public Task<BookingDetailDto> Cancel(int id, CancelRequest req, CancellationToken ct) =>
        bookings.CancelAsync(id, User.GetUserId(), isStaff: false, User.Actor(), req.Reason, ct);
}

[ApiController]
[Route("api/webhooks")]
public class WebhooksController(PaymentService payments) : ControllerBase
{
    /// <summary>Receives PayGate events. The raw body is needed to check the signature.</summary>
    [HttpPost("paygate")]
    public async Task<IActionResult> PayGate(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body);
        var payload = await reader.ReadToEndAsync(ct);
        var result = await payments.HandleWebhookAsync(payload, Request.Headers["PayGate-Signature"].FirstOrDefault(), ct);
        return Ok(new { received = true, result });
    }
}

[ApiController]
[Authorize(Policy = Policies.Staff)]
[Route("api/crm")]
public class CrmController(CrmService crm, BookingService bookings) : ControllerBase
{
    [HttpGet("dashboard")]
    public Task<DashboardDto> Dashboard(CancellationToken ct) => crm.DashboardAsync(ct);

    [HttpGet("bookings")]
    public Task<PagedResult<BookingSummaryDto>> Bookings(string? status, string? search, int page = 1, int pageSize = 20, CancellationToken ct = default) =>
        crm.ListBookingsAsync(status, search, page, pageSize, ct);

    [HttpGet("bookings/{id:int}")]
    public Task<BookingDetailDto> Booking(int id, CancellationToken ct) => crm.GetBookingAsync(id, ct);

    [HttpPost("bookings/{id:int}/notes")]
    public Task<NoteDto> AddNote(int id, AddNoteRequest req, CancellationToken ct) =>
        crm.AddNoteAsync(id, User.GetUserId(), User.FindFirst("name")?.Value ?? "Staff", req.Text, ct);

    [HttpPost("bookings/{id:int}/cancel")]
    public Task<BookingDetailDto> Cancel(int id, CancelRequest req, CancellationToken ct) =>
        bookings.CancelAsync(id, User.GetUserId(), isStaff: true, User.Actor(), req.Reason, ct);

    [HttpPost("bookings/{id:int}/retry-supplier")]
    public Task<BookingDetailDto> RetrySupplier(int id, CancellationToken ct) => bookings.RetrySupplierAsync(id, User.Actor(), ct);

    [HttpGet("customers")]
    public Task<IReadOnlyList<CustomerDto>> Customers(string? search, CancellationToken ct) => crm.ListCustomersAsync(search, ct);
}

[ApiController]
[Authorize(Policy = Policies.AdminOnly)]
[Route("api/admin/users")]
public class AdminController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<UserDto>> List(CancellationToken ct) =>
        (await db.Users.AsNoTracking().OrderBy(u => u.Role).ThenBy(u => u.FullName).ToListAsync(ct)).Select(u => u.ToDto()).ToList();

    [HttpPut("{id:int}/role")]
    public async Task<UserDto> ChangeRole(int id, ChangeRoleRequest req, CancellationToken ct)
    {
        if (!Roles.All.Contains(req.Role)) throw AppException.BadRequest("INVALID_ROLE", $"Role must be one of: {string.Join(", ", Roles.All)}.");
        if (id == User.GetUserId()) throw AppException.Conflict("OWN_ROLE", "You cannot change your own role.");
        var user = await db.Users.FindAsync([id], ct) ?? throw AppException.NotFound("User");
        user.Role = req.Role;
        await db.SaveChangesAsync(ct);
        return user.ToDto();
    }
}
