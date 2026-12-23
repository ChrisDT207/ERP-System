using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Web.Controllers;

public class AccountController(SignInManager<AppUser> signIn, UserManager<AppUser> users, ErpDbContext db) : Controller
{
    [AllowAnonymous]
    public IActionResult Login(string? returnUrl) =>
        User.Identity?.IsAuthenticated == true
            ? RedirectToAction("Index", "Home")
            : View(new LoginInput { ReturnUrl = returnUrl });

    [HttpPost, AllowAnonymous]
    public async Task<IActionResult> Login(LoginInput input)
    {
        if (!ModelState.IsValid) return View(input);

        var user = await users.FindByEmailAsync(input.Email.Trim());
        if (user is not null)
        {
            var result = await signIn.PasswordSignInAsync(user, input.Password, input.RememberMe, lockoutOnFailure: true);
            db.AddAuditEvent(result.Succeeded ? "Signed in" : "Sign-in failed", "User", user.FullName, user.Id, user);
            await db.SaveChangesAsync();
            if (result.Succeeded)
                return Url.IsLocalUrl(input.ReturnUrl) ? Redirect(input.ReturnUrl!) : RedirectToAction("Index", "Home");
        }

        // The same message for every case, so it does not reveal which accounts exist or are locked.
        ModelState.AddModelError("", "That email and password did not work. After five wrong attempts an account is locked for 10 minutes.");
        return View(input);
    }

    [HttpPost]
    public async Task<IActionResult> Logout()
    {
        await signIn.SignOutAsync();
        return RedirectToAction(nameof(Login));
    }

    public IActionResult ChangePassword() => View(new ChangePasswordInput());

    [HttpPost]
    public async Task<IActionResult> ChangePassword(ChangePasswordInput input)
    {
        if (ModelState.IsValid && input.NewPassword == input.CurrentPassword)
            ModelState.AddModelError(nameof(input.NewPassword), "Choose a password that differs from the current one.");
        if (!ModelState.IsValid) return View(input);

        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();

        user.MustChangePassword = false; // Saved by ChangePasswordAsync, and only if that succeeds.
        var result = await users.ChangePasswordAsync(user, input.CurrentPassword, input.NewPassword);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors) ModelState.AddModelError("", error.Description);
            return View(input);
        }

        db.AddAuditEvent("Password changed", "User", user.FullName, user.Id);
        await db.SaveChangesAsync();
        await signIn.RefreshSignInAsync(user);
        TempData["Flash"] = "Your password has been changed.";
        return RedirectToAction("Index", "Home");
    }

    [AllowAnonymous]
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View("Message", ("You don’t have access to this", "Your role does not include this. Ask an administrator if you need it."));
    }
}
