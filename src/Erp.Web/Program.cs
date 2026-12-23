using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.AddOptions<ErpOptions>().BindConfiguration("Erp");
services.AddSingleton(TimeProvider.System);
services.AddSingleton<Display>();
services.AddHttpContextAccessor();
services.AddScoped<ICurrentUser, CurrentUser>();
services.AddScoped<UnitOfWork>();
services.AddScoped<StockService>();
services.AddScoped<SalesService>();
services.AddScoped<PurchasingService>();
services.AddScoped<InvoiceService>();
services.AddScoped<ReorderService>();
services.AddScoped<ReportService>();
services.AddScoped<DatabaseSetup>();

services.AddDbContext<ErpDbContext>((provider, options) =>
    options.UseSqlServer(provider.GetRequiredService<IConfiguration>().GetConnectionString("Erp")));

services.AddIdentity<AppUser, IdentityRole>(options =>
    {
        // Length matters more than forced symbols, which push people towards "Password1!".
        options.Password.RequiredLength = 10;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireDigit = false;
        options.Password.RequiredUniqueChars = 5;
        options.User.RequireUniqueEmail = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
    })
    .AddEntityFrameworkStores<ErpDbContext>()
    .AddDefaultTokenProviders()
    .AddSignInManager<ErpSignInManager>()
    .AddClaimsPrincipalFactory<ErpClaimsFactory>();

// Deactivated users and changed roles take effect within a minute instead of the default 30.
services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));

services.ConfigureApplicationCookie(options =>
{
    // Browsers share cookies between ports, so the default name would clash with other local apps.
    options.Cookie.Name = "Erp.SignIn";
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.Cookie.SameSite = SameSiteMode.Lax;
});

// Everything needs a signed-in user unless it opts out with [AllowAnonymous].
services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

services.AddControllersWithViews(options =>
{
    options.Filters.Add<AutoValidateAntiforgeryTokenAttribute>();
    options.Filters.Add<RequirePasswordChangeFilter>();
})
// The browser's own checks and the server do the validation, so the markup for a script library is left out.
.AddViewOptions(options => options.HtmlHelperOptions.ClientValidationEnabled = false);
services.AddAntiforgery(options => options.Cookie.Name = "Erp.Antiforgery");
services.Configure<CookieTempDataProviderOptions>(options => options.Cookie.Name = "Erp.TempData");
services.AddRouting(options => options.LowercaseUrls = true);

var app = builder.Build();

// The browser sends numbers and dates in one fixed format, whatever the server's own language is.
app.UseRequestLocalization("en-US");

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseStatusCodePagesWithReExecute("/Home/Status/{0}");

// Scripts and styles only from this site, so injected markup cannot run anything.
var contentPolicy = "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'"
    + (app.Environment.IsDevelopment() ? "; connect-src 'self' ws: wss: http://localhost:* https://localhost:*" : "");
app.Use((context, next) =>
{
    context.Response.Headers.ContentSecurityPolicy = contentPolicy;
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "same-origin";
    return next();
});

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets().AllowAnonymous();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}").WithStaticAssets();

using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<DatabaseSetup>().RunAsync();
}

app.Run();

/// <summary>Visible to the integration tests.</summary>
public partial class Program;
