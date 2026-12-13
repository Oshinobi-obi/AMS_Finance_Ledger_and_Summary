// e-LEDGER (AMS Finance Ledger & Summary)
// Finance's site for the Supplies Ledger Cards and the Office / Other Supplies summaries.
// It reads the same database as e-SRS and e-PINS (database update 022 must be run first).

using System.Security.Claims;
using AMS_Finance.Components;
using AMS_Finance.Data;
using AMS_Finance.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Connection string: User Secrets on my PC, appsettings.Production.json on the server. Never in appsettings.json.
var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException(
        "ConnectionStrings:Default is empty. Run in the project folder: " +
        "dotnet user-secrets set \"ConnectionStrings:Default\" \"server=localhost;port=3306;database=ams_stockwatch;user=...;password=...;\"");

// Sign-in keys saved in MySQL (finance_data_protection_keys), apart from e-PINS's keys
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("AMS_Finance")
    .AddKeyManagementOptions(o => o.XmlRepository = new FinanceKeyRepository(connectionString));
// Encrypted with Windows DPAPI where the server allows it. Shared hosts usually don't,
// so it can be turned off with "DataProtection:UseDpapi": false (like e-PINS).
if (OperatingSystem.IsWindows() && builder.Configuration.GetValue("DataProtection:UseDpapi", true))
    dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(o => o.DetailedErrors = builder.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("DetailedErrors"));

builder.Services.AddDbContextFactory<FinanceDb>(o => o.UseMySql(connectionString, ServerVersion.Parse("8.0.46-mysql")));
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<LedgerData>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/login";
        options.Cookie.Name = "ams_finance_auth";
        options.Cookie.HttpOnly = true;
        // "Auth:AllowHttpCookies": true is only for a server without HTTPS yet (like e-PINS).
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() || builder.Configuration.GetValue("Auth:AllowHttpCookies", false)
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnValidatePrincipal = SessionGuard.ValidatePrincipalAsync;
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Finance", p => p.RequireRole("Finance", "SuperAdmin"));
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, RevalidatingAuthStateProvider>();

// Sign-in limit per computer: plenty for an office, far too few for a password guessing bot.
builder.Services.AddRateLimiter(o =>
{
    o.AddPolicy("login", http => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = 40, Window = TimeSpan.FromMinutes(5), QueueLimit = 0 }));
    o.OnRejected = (ctx, _) =>
    {
        ctx.HttpContext.Response.StatusCode = StatusCodes.Status303SeeOther;
        ctx.HttpContext.Response.Headers.Location = "/login?error=" + Uri.EscapeDataString("Too many sign-in attempts from this computer. Wait 5 minutes, then try again.");
        return ValueTask.CompletedTask;
    };
});

builder.AddSecurityOptions();   // HSTS for a year, form-protection cookie only over HTTPS

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
if (!app.Configuration.GetValue("Auth:AllowHttpCookies", false))
    app.UseHttpsRedirection();

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// No caching (the pages and files have Finance figures) and the security headers (Services/SecurityHeaders.cs)
app.UseSecurityHeaders();

app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// ------------------------------------------------------------------ sign in / out, password

static string SafeLocal(string? url) =>
    !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//") && !url.StartsWith("/\\") ? url : "/";

static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

// A new session id at sign-in; the same one when the cookie is only made again (see SignedOutSessions)
static Task SignInCookieAsync(HttpContext http, FinanceUser user, bool remember, string? sessionId = null) =>
    http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, AuthService.Principal(user, sessionId ?? SignedOutSessions.NewId()), new AuthenticationProperties
    {
        IsPersistent = remember,
        ExpiresUtc = remember ? DateTimeOffset.UtcNow.AddDays(7) : DateTimeOffset.UtcNow.AddHours(8),
    });

app.MapPost("/account/login", async (HttpContext http, AuthService auth, IAntiforgery antiforgery) =>
{
    await antiforgery.ValidateRequestAsync(http);
    var form = await http.Request.ReadFormAsync();
    var returnUrl = form["returnUrl"].ToString();
    var result = await auth.SignInAsync(form["username"].ToString(), form["password"].ToString(), Ip(http));
    if (result.User is null)
    {
        var back = string.IsNullOrEmpty(returnUrl) ? "" : $"&returnUrl={Uri.EscapeDataString(returnUrl)}";
        return Results.LocalRedirect($"/login?error={Uri.EscapeDataString(result.Error ?? "Sign-in failed.")}{back}");
    }
    await SignInCookieAsync(http, result.User, form.ContainsKey("rememberMe"));
    return result.User.RequirePasswordChange
        ? Results.LocalRedirect("/account/password?required=true")
        : Results.LocalRedirect(SafeLocal(returnUrl));
}).RequireRateLimiting("login");

app.MapPost("/account/logout", async (HttpContext http, IAntiforgery antiforgery, IDbContextFactory<FinanceDb> dbFactory, ILogger<AuthService> log) =>
{
    // A sign-out sent from another website has no form token: ignore it, the user stays signed in
    if (!await antiforgery.IsRequestValidAsync(http))
        return Results.LocalRedirect("/");
    // Copies of this sign-in cookie stop working too (Services/SignedOutSessions.cs)
    await using (var db = await dbFactory.CreateDbContextAsync())
        await SignedOutSessions.RecordAsync(db, http.User.FindFirstValue(SignedOutSessions.Claim), log);
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.LocalRedirect("/login?signedOut=true");
});

// Password change is a normal form post, so the new sign-in cookie is made in the same step.
app.MapPost("/account/change-password", async (HttpContext http, AuthService auth, IAntiforgery antiforgery, IDbContextFactory<FinanceDb> dbFactory) =>
{
    await antiforgery.ValidateRequestAsync(http);
    if (!uint.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        return Results.LocalRedirect("/login");
    var form = await http.Request.ReadFormAsync();
    var next = form["newPassword"].ToString();
    string? error = next != form["confirmPassword"].ToString()
        ? "The new passwords don't match."
        : await auth.ChangePasswordAsync(userId, form["currentPassword"].ToString(), next, Ip(http));
    if (error is not null)
        return Results.LocalRedirect($"/account/password?error={Uri.EscapeDataString(error)}");

    await using var db = await dbFactory.CreateDbContextAsync();
    var user = await db.Users.AsNoTracking().FirstAsync(u => u.UserId == userId);
    var current = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    await SignInCookieAsync(http, user, current.Properties?.IsPersistent ?? false, http.User.FindFirstValue(SignedOutSessions.Claim));
    return Results.LocalRedirect("/?passwordChanged=true");
}).RequireAuthorization("Finance");

// ------------------------------------------------------------------ Excel files

const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

static int YearOf(int? year) => year is >= 2000 and <= 2100 ? year.Value : PhTime.Now.Year;

static bool MustChangePassword(HttpContext http) => http.User.FindFirstValue("MustChangePassword") == "1";

// Problems go back as plain text: the page shows it in its message box (js/finance.js).
static IResult Problem(string message, int status) => Results.Text(message, "text/plain; charset=utf-8", statusCode: status);

const string ServerProblem = "The file couldn't be made because of a problem on the server. Try again. If it keeps happening, tell AMS.";

app.MapGet("/export/ledger/{itemId:int}", async (HttpContext http, int itemId, int? year, LedgerData data, ILogger<LedgerData> log) =>
{
    if (MustChangePassword(http)) return Results.LocalRedirect("/account/password?required=true");
    var y = YearOf(year);
    try
    {
        var item = await data.ItemAsync(itemId, http.RequestAborted);
        if (item is null) return Problem("That item isn't in e-PINS anymore. Reload the page to see the current list.", StatusCodes.Status404NotFound);
        var ledger = (await data.LedgersAsync(itemId, http.RequestAborted)).GetValueOrDefault(itemId) ?? ItemLedger.Empty;
        return Results.File(LedgerExcel.LedgerCard(item, ledger, y), Xlsx, LedgerExcel.LedgerFileName(item, y));
    }
    catch (Exception ex) when (!http.RequestAborted.IsCancellationRequested)
    {
        log.LogError(ex, "Ledger card {ItemId} for {Year} failed", itemId, y);
        return Problem(ServerProblem, StatusCodes.Status500InternalServerError);
    }
}).RequireAuthorization("Finance");

app.MapGet("/export/summary/{group}", async (HttpContext http, string group, int? year, int? from, int? to, int? month, LedgerData data, ILogger<LedgerData> log) =>
{
    if (MustChangePassword(http)) return Results.LocalRedirect("/account/password?required=true");
    if (FinanceGroup.Parse(group) is not { } g) return Problem("There's no summary by that name.", StatusCodes.Status404NotFound);
    var y = YearOf(year);
    // The months Finance ticked, from and to (both 1-12). Left out: the whole year. ("month" is the older
    // "as of the end of" link, January to that month.)
    var span = MonthSpan.Of(y, from, to ?? month);
    try
    {
        var ledgers = await data.LedgersAsync(ct: http.RequestAborted);
        var items = LedgerData.InSummary(await data.ItemsAsync(http.RequestAborted), ledgers, g, span);
        return Results.File(LedgerExcel.GroupSummary(g, span, items), Xlsx, LedgerExcel.SummaryFileName(g, span));
    }
    catch (Exception ex) when (!http.RequestAborted.IsCancellationRequested)
    {
        log.LogError(ex, "{Group} summary for {Year}, months {From}-{To} failed", g, y, span.From, span.To);
        return Problem(ServerProblem, StatusCodes.Status500InternalServerError);
    }
}).RequireAuthorization("Finance");

// Item photos from the e-PINS catalog, for the ledger card's item picker. Unlike the rest of the site the
// browser may keep them: the address has the photo's version (?v=), which changes when e-PINS gets a new one.
app.MapGet("/photos/{itemId:int}", async (HttpContext http, int itemId, LedgerData data) =>
{
    var photo = await data.PhotoAsync(itemId, http.RequestAborted);
    if (photo is null) return Results.NotFound();
    var h = http.Response.Headers;
    h.CacheControl = "private, max-age=2592000, immutable";
    h.Remove("Pragma");
    h.Remove("Expires");
    return Results.File(photo.Content, photo.ContentType);
}).RequireAuthorization("Finance");

app.Run();
