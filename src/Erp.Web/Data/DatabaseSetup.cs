using Erp.Web.Domain;
using Erp.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Erp.Web.Data;

/// <summary>Runs at startup: optional migration, the roles, and the first users.</summary>
public class DatabaseSetup(
    ErpDbContext db, UserManager<AppUser> users, RoleManager<IdentityRole> roles, IOptions<ErpOptions> options,
    DbContextOptions<ErpDbContext> dbOptions, IHostEnvironment environment, TimeProvider clock, ILogger<DatabaseSetup> logger)
{
    public async Task RunAsync()
    {
        var settings = options.Value;
        if (settings.MigrateOnStartup) await db.Database.MigrateAsync();

        foreach (var role in Roles.All)
        {
            if (!await roles.RoleExistsAsync(role)) Check(await roles.CreateAsync(new IdentityRole(role)));
        }

        if (await db.Users.AnyAsync()) return;

        if (settings.SeedDemoData)
        {
            // The demo passwords are published in the README.
            if (environment.IsProduction())
                throw new InvalidOperationException("Erp:SeedDemoData must not be used in production.");
            if (!await db.Products.AnyAsync()) await new DemoData(dbOptions, options, clock).SeedAsync();
            // Last, because an empty user table is the sign that the setup has not finished.
            foreach (var (name, email, role) in DemoData.Users) await CreateUserAsync(name, email, DemoData.Password, role);
            logger.LogInformation("Created the demo data. See the README for the sign-in details.");
        }
        else if (settings.BootstrapAdmin is { Email: { Length: > 0 } email, Password: { Length: > 0 } password })
        {
            await CreateUserAsync("Administrator", email, password, Roles.Admin, mustChangePassword: true);
            logger.LogInformation("Created the first administrator.");
        }
        else
        {
            logger.LogWarning("There are no users yet. Set Erp:BootstrapAdmin:Email and Erp:BootstrapAdmin:Password.");
        }
    }

    public async Task<AppUser> CreateUserAsync(string name, string email, string password, string role, bool mustChangePassword = false)
    {
        var user = new AppUser { FullName = name, UserName = email, Email = email, MustChangePassword = mustChangePassword };
        Check(await users.CreateAsync(user, password));
        Check(await users.AddToRoleAsync(user, role));
        return user;
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }
}
