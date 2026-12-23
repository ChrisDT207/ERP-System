using System.Security.Claims;
using Erp.Web.Domain;

namespace Erp.Web.Services;

public interface ICurrentUser
{
    string? Id { get; }
    string Name { get; }

    /// <summary>Managers and admins see costs and profit, and may do everything the teams can.</summary>
    bool IsManager { get; }
    bool CanSell { get; }
    bool CanHandleStock { get; }
}

public static class ErpClaims
{
    public const string FullName = "full_name";
    public const string MustChangePassword = "must_change_password";
}

public class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public string? Id => Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
    public string Name => Principal?.FindFirstValue(ErpClaims.FullName) ?? "System";

    public bool IsManager => IsIn(Roles.ManagerOrAdmin);
    public bool CanSell => IsIn(Roles.CanSell);
    public bool CanHandleStock => IsIn(Roles.CanHandleStock);

    private bool IsIn(string roles) => Principal is { } p && roles.Split(',').Any(p.IsInRole);
}
