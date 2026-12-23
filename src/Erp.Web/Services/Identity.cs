using System.Security.Claims;
using Erp.Web.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace Erp.Web.Services;

public class ErpSignInManager(
    UserManager<AppUser> users, IHttpContextAccessor accessor, IUserClaimsPrincipalFactory<AppUser> claims,
    IOptions<IdentityOptions> options, ILogger<SignInManager<AppUser>> logger,
    IAuthenticationSchemeProvider schemes, IUserConfirmation<AppUser> confirmation)
    : SignInManager<AppUser>(users, accessor, claims, options, logger, schemes, confirmation)
{
    public override async Task<bool> CanSignInAsync(AppUser user) => user.IsActive && await base.CanSignInAsync(user);
}

public class ErpClaimsFactory(UserManager<AppUser> users, RoleManager<IdentityRole> roles, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser, IdentityRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(ErpClaims.FullName, user.FullName));
        if (user.MustChangePassword) identity.AddClaim(new Claim(ErpClaims.MustChangePassword, "true"));
        return identity;
    }
}

/// <summary>Keeps users with a temporary password on the change-password page until they pick their own.</summary>
public class RequirePasswordChangeFilter : IAsyncActionFilter
{
    public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var mustChange = context.HttpContext.User.HasClaim(ErpClaims.MustChangePassword, "true");
        if (!mustChange || (string?)context.RouteData.Values["controller"] == "Account") return next();
        context.Result = new RedirectToActionResult("ChangePassword", "Account", null);
        return Task.CompletedTask;
    }
}
