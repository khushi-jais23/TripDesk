using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using TripDesk.Api.Common;
using TripDesk.Api.Contracts;
using TripDesk.Api.Data;
using TripDesk.Api.Domain;

namespace TripDesk.Api.Auth;

public class JwtOptions
{
    public string Issuer { get; set; } = "TripDesk";
    public string Audience { get; set; } = "TripDesk.Web";
    public string Key { get; set; } = "";
    public int ExpiryMinutes { get; set; } = 120;
}

public static class ClaimsExtensions
{
    public static int GetUserId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id)
            ? id
            : throw new AppException(401, "UNAUTHORIZED", "Missing user id in token.");

    public static string Actor(this ClaimsPrincipal user) =>
        $"{user.FindFirstValue("role")?.ToLowerInvariant() ?? "user"}:{user.FindFirstValue(JwtRegisteredClaimNames.Email)}";

    public static bool IsStaff(this ClaimsPrincipal user) => user.IsInRole(Roles.Agent) || user.IsInRole(Roles.Admin);
}

public class AuthService(AppDbContext db, IPasswordHasher<User> hasher, IOptions<JwtOptions> jwtOptions)
{
    private readonly JwtOptions _jwt = jwtOptions.Value;

    public async Task<AuthResponse> RegisterAsync(RegisterRequest req, CancellationToken ct)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            throw AppException.Conflict("EMAIL_TAKEN", "An account with this email already exists.");

        var user = new User { Email = email, FullName = req.FullName.Trim(), Phone = req.Phone?.Trim(), Role = Roles.Customer };
        user.PasswordHash = hasher.HashPassword(user, req.Password);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return Issue(user);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest req, CancellationToken ct)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, ct);
        // Same message for unknown email and wrong password, so accounts can't be probed.
        if (user is null || hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password) == PasswordVerificationResult.Failed)
            throw new AppException(401, "INVALID_CREDENTIALS", "Email or password is incorrect.");
        return Issue(user);
    }

    private AuthResponse Issue(User user)
    {
        var expires = DateTime.UtcNow.AddMinutes(_jwt.ExpiryMinutes);
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            Expires = expires,
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = user.Id.ToString(),
                [JwtRegisteredClaimNames.Email] = user.Email,
                ["name"] = user.FullName,
                ["role"] = user.Role,
            },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.Key)), SecurityAlgorithms.HmacSha256),
        });
        return new AuthResponse(token, expires, user.ToDto());
    }
}
