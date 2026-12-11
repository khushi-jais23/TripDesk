using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TripDesk.Api.Domain;

namespace TripDesk.Api.Data;

/// <summary>Creates demo accounts for local development. Passwords are test values only.</summary>
public static class DbSeeder
{
    public static async Task SeedAsync(AppDbContext db, IPasswordHasher<User> hasher)
    {
        if (await db.Users.AnyAsync()) return;

        var users = new[]
        {
            new User { Email = "admin@tripdesk.test", FullName = "Asha Admin", Role = Roles.Admin },
            new User { Email = "agent@tripdesk.test", FullName = "Arjun Agent", Role = Roles.Agent },
            new User { Email = "customer@tripdesk.test", FullName = "Riya Customer", Phone = "+91 90000 00000", Role = Roles.Customer },
        };
        var passwords = new[] { "Admin@123", "Agent@123", "Customer@123" };

        for (var i = 0; i < users.Length; i++)
            users[i].PasswordHash = hasher.HashPassword(users[i], passwords[i]);

        db.Users.AddRange(users);
        await db.SaveChangesAsync();
    }
}
