using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

public record UserRow(AppUser User, string Role);

[Authorize(Roles = Roles.Admin)]
public class UsersController(ErpDbContext db, ICurrentUser user, UserManager<AppUser> users) : ErpController(db)
{
    public async Task<IActionResult> Index()
    {
        var roleByUser = await (from link in Db.UserRoles
                                join role in Db.Roles on link.RoleId equals role.Id
                                select new { link.UserId, role.Name }).ToDictionaryAsync(r => r.UserId, r => r.Name!);
        var all = await Db.Users.OrderByDescending(u => u.IsActive).ThenBy(u => u.FullName).ToListAsync();
        return View(all.Select(u => new UserRow(u, roleByUser.GetValueOrDefault(u.Id, ""))).ToList());
    }

    public IActionResult Create() => View("Form", new UserInput());

    [HttpPost]
    public async Task<IActionResult> Create(UserInput input)
    {
        if (string.IsNullOrEmpty(input.Password)) ModelState.AddModelError(nameof(input.Password), "Set a temporary password.");
        ValidateRole(input);
        if (!ModelState.IsValid) return View("Form", input);

        await using var transaction = await Db.Database.BeginTransactionAsync();
        var account = new AppUser
        {
            FullName = input.FullName.Trim(), UserName = input.Email.Trim(), Email = input.Email.Trim(),
            IsActive = input.IsActive, MustChangePassword = true,
        };
        if (!Succeeded(await users.CreateAsync(account, input.Password!)) || !Succeeded(await users.AddToRoleAsync(account, input.Role)))
            return View("Form", input);
        await transaction.CommitAsync();
        Flash($"{account.FullName} was added and must choose a new password at first sign-in.");
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Edit(string id)
    {
        if (await users.FindByIdAsync(id) is not { } account) return NotFound();
        return View("Form", new UserInput
        {
            Id = account.Id, FullName = account.FullName, Email = account.Email!, IsActive = account.IsActive,
            Role = (await users.GetRolesAsync(account)).FirstOrDefault() ?? Roles.Sales,
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(string id, UserInput input)
    {
        if (await users.FindByIdAsync(id) is not { } account) return NotFound();
        input.Id = id;
        ValidateRole(input);
        // Guarantees that there is always at least one working admin.
        if (id == user.Id && (!input.IsActive || input.Role != Roles.Admin))
            ModelState.AddModelError("", "You cannot remove your own admin access. Ask another admin to do it.");
        if (id == user.Id && !string.IsNullOrEmpty(input.Password))
            ModelState.AddModelError(nameof(input.Password), "Use “Change password” for your own account.");
        if (!ModelState.IsValid) return View("Form", input);

        await using var transaction = await Db.Database.BeginTransactionAsync();
        account.FullName = input.FullName.Trim();
        account.Email = account.UserName = input.Email.Trim();
        account.IsActive = input.IsActive;
        if (!Succeeded(await users.UpdateAsync(account))) return View("Form", input);

        if (!string.IsNullOrEmpty(input.Password))
        {
            account.MustChangePassword = true;
            var token = await users.GeneratePasswordResetTokenAsync(account);
            if (!Succeeded(await users.ResetPasswordAsync(account, token, input.Password))) return View("Form", input);
            await users.SetLockoutEndDateAsync(account, null);
            Db.AddAuditEvent("Password reset", "User", account.FullName, id);
        }

        var oldRoles = await users.GetRolesAsync(account);
        if (!oldRoles.SequenceEqual([input.Role]))
        {
            if (!Succeeded(await users.RemoveFromRolesAsync(account, oldRoles)) || !Succeeded(await users.AddToRoleAsync(account, input.Role)))
                return View("Form", input);
            Db.AddAuditEvent("Role changed", "User", $"{account.FullName}: {string.Join(", ", oldRoles)} → {input.Role}", id);
        }

        await Db.SaveChangesAsync();
        // Ends the user's sessions elsewhere, so a deactivation or role change takes effect.
        if (id != user.Id && !Succeeded(await users.UpdateSecurityStampAsync(account))) return View("Form", input);
        await transaction.CommitAsync();
        Flash("Changes saved.");
        return RedirectToAction(nameof(Index));
    }

    private void ValidateRole(UserInput input)
    {
        if (!Roles.All.Contains(input.Role)) ModelState.AddModelError(nameof(input.Role), "Choose a role.");
    }

    private bool Succeeded(IdentityResult result)
    {
        // The email doubles as the user name, so a taken address is reported twice; show it once.
        foreach (var error in result.Errors.Where(e => e.Code != nameof(IdentityErrorDescriber.DuplicateUserName)))
            ModelState.AddModelError("", error.Description);
        return result.Succeeded;
    }
}

[Authorize(Roles = Roles.Admin)]
public class AuditController(ErpDbContext db) : Controller
{
    public async Task<IActionResult> Index(string? q, string? type, int page = 1)
    {
        var query = db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            q = q.Trim();
            query = query.Where(a => a.Summary.Contains(q) || a.UserName.Contains(q) || a.Action.Contains(q));
        }
        if (!string.IsNullOrEmpty(type)) query = query.Where(a => a.EntityType == type);
        return View(await query.OrderByDescending(a => a.Id).ToPagedListAsync(page));
    }
}
