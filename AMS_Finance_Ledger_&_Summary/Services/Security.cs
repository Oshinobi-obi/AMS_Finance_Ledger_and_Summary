// Sign-in for e-LEDGER (the Finance site). Finance accounts are made in e-PINS > Accounts (role "Finance"),
// so this site uses the same users table and the same rules as e-PINS:
//   5 wrong passwords lock the account for 15 minutes, every try goes to login_attempts,
//   and an open session is checked against the database every 5 minutes
//   (deactivated, role changed, password changed or signed out on any copy of the cookie means signed out).
// AMS Super Admins can sign in too, so AMS can check the site.

using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using AMS_Finance.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace AMS_Finance.Services;

public sealed record LoginResult(FinanceUser? User, string? Error);

public sealed class AuthService(IDbContextFactory<FinanceDb> dbFactory)
{
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private const int TargetBcryptCost = 12;
    private const string GenericError = "Incorrect username or password.";

    public async Task<LoginResult> SignInAsync(string username, string password, string? ip)
    {
        username = username.Trim();
        await using var db = await dbFactory.CreateDbContextAsync();
        var now = PhTime.Now;

        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username);
        if (user is null)
        {
            await LogAttemptAsync(db, username, ip, false);
            return new(null, GenericError);
        }
        if (user.LockedUntil is { } until && until > now)
        {
            var minutes = (int)Math.Ceiling((until - now).TotalMinutes);
            return new(null, $"Too many failed attempts. Try again in {minutes} minute{(minutes == 1 ? "" : "s")}.");
        }

        bool ok;
        try { ok = BCrypt.Net.BCrypt.Verify(password, user.PasswordHash); }
        catch (BCrypt.Net.SaltParseException) { ok = false; }

        if (!ok)
        {
            if (++user.FailedLoginAttempts >= MaxFailedAttempts)
            {
                user.LockedUntil = now.Add(LockoutDuration);
                user.FailedLoginAttempts = 0;
            }
            await db.SaveChangesAsync();
            await LogAttemptAsync(db, username, ip, false);
            return new(null, GenericError);
        }

        // Right password, but this site is only for Finance.
        if (!user.MaySignIn)
        {
            await LogAttemptAsync(db, username, ip, false);
            return new(null, "This sign-in is for Finance accounts. Ask the AMS Super Admin for one.");
        }
        if (!user.IsActive)
        {
            await LogAttemptAsync(db, username, ip, false);
            return new(null, "This account is deactivated. Ask the AMS Super Admin to turn it back on.");
        }

        user.FailedLoginAttempts = 0;
        user.LockedUntil = null;
        user.LastLoginAt = now;
        if (BCrypt.Net.BCrypt.PasswordNeedsRehash(user.PasswordHash, TargetBcryptCost))
            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password, TargetBcryptCost);
        await db.SaveChangesAsync();
        await LogActivityAsync(db, user.UserId, "Login", "Signed in to e-LEDGER", ip);
        await LogAttemptAsync(db, username, ip, true);
        return new(user, null);
    }

    /// Changes the signed-in user's own password. Returns an error message, or null when it worked.
    public async Task<string?> ChangePasswordAsync(uint userId, string current, string next, string? ip)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.UserId == userId);
        if (user is null) return "Your account wasn't found. Sign in again.";

        bool ok;
        try { ok = BCrypt.Net.BCrypt.Verify(current, user.PasswordHash); }
        catch (BCrypt.Net.SaltParseException) { ok = false; }
        if (!ok) return "Your current password is wrong.";
        if (PasswordProblem(next, user.Username) is { } problem) return problem;
        if (PasswordRules.IsSamplePassword(next)) return "That password is public, so it isn't safe. Choose a different one.";
        if (BCrypt.Net.BCrypt.Verify(next, user.PasswordHash)) return "Use a password different from your current one.";

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(next, TargetBcryptCost);
        user.RequirePasswordChange = false;
        await db.SaveChangesAsync();
        await LogActivityAsync(db, user.UserId, "Password", "Changed own password on e-LEDGER", ip);
        return null;
    }

    /// Same rules as e-PINS for Finance and Super Admin accounts: 12 or more characters with a letter and
    /// a number, not a common password and not the username (Services/PasswordRules.cs).
    public static string? PasswordProblem(string password, string? username = null) =>
        PasswordRules.Problem(password, username, PasswordRules.StrictMinLength);

    // sessionId: a new one at sign-in, the same one when the cookie is only refreshed (see SignedOutSessions)
    public static ClaimsPrincipal Principal(FinanceUser user, string sessionId) => new(new ClaimsIdentity(
    [
        new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
        new(ClaimTypes.Name, user.Username),
        new(ClaimTypes.Role, user.Role),
        new("FullName", user.Name),
        new("MustChangePassword", user.RequirePasswordChange ? "1" : "0"),
        new(SessionGuard.StampClaim, SessionGuard.PasswordStamp(user.PasswordHash)),
        new(SignedOutSessions.Claim, sessionId),
    ], CookieAuthenticationDefaults.AuthenticationScheme));

    public static Task LogActivityAsync(FinanceDb db, uint userId, string type, string description, string? ip) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO user_activities (user_id, activity_type, description, ip_address, created_at) VALUES ({userId}, {type}, {description}, {ip}, {PhTime.Now})");

    private static Task LogAttemptAsync(FinanceDb db, string username, string? ip, bool ok) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO login_attempts (username, ip_address, was_successful) VALUES ({username}, {ip}, {ok})");
}

public static class SessionGuard
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(5);
    public const string StampClaim = "pwd_stamp";
    private const string CheckedKey = "checked_at";

    /// A short fingerprint of the password hash. It changes when the password changes,
    /// without putting the hash itself in the cookie.
    public static string PasswordStamp(string passwordHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash)))[..16];

    public static async Task<bool> IsStillValidAsync(ClaimsPrincipal principal, IDbContextFactory<FinanceDb> dbFactory, CancellationToken ct = default)
    {
        if (!uint.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return false;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == id, ct);
        return u is not null
            && u.IsActive
            && u.MaySignIn
            && principal.FindFirstValue(ClaimTypes.Role) == u.Role
            && principal.FindFirstValue(StampClaim) == PasswordStamp(u.PasswordHash)
            && !await SignedOutSessions.IsSignedOutAsync(db, principal.FindFirstValue(SignedOutSessions.Claim), ct);
    }

    /// Cookie check on every request (one database query per 5 minutes per user at most).
    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        if (context.Principal is null) return;
        var props = context.Properties;
        if (props.Items.TryGetValue(CheckedKey, out var last) &&
            DateTimeOffset.TryParse(last, out var at) && DateTimeOffset.UtcNow - at < CheckEvery)
            return;

        bool valid;
        try
        {
            var dbFactory = context.HttpContext.RequestServices.GetRequiredService<IDbContextFactory<FinanceDb>>();
            valid = await IsStillValidAsync(context.Principal, dbFactory, context.HttpContext.RequestAborted);
        }
        catch (Exception)
        {
            return;   // database problem: don't sign everyone out, try again on the next request
        }

        if (!valid)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }
        props.Items[CheckedKey] = DateTimeOffset.UtcNow.ToString("O");
        context.ShouldRenew = true;
    }
}

/// Checks the user of an OPEN page every 5 minutes, so a deactivated account is sent to the
/// sign-in page even if the page is never reloaded.
public sealed class RevalidatingAuthStateProvider(ILoggerFactory loggerFactory, IDbContextFactory<FinanceDb> dbFactory)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => SessionGuard.CheckEvery;

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState state, CancellationToken ct)
    {
        if (state.User.Identity?.IsAuthenticated != true) return true;
        try { return await SessionGuard.IsStillValidAsync(state.User, dbFactory, ct); }
        catch (Exception) { return true; }   // keep the page usable if the database has a problem
    }
}

/// The site's sign-in keys (for cookies and form tokens), saved in finance_data_protection_keys
/// (database update 022), so a restart or a new publish doesn't sign everyone out.
public sealed class FinanceKeyRepository(string connectionString) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        var list = new List<XElement>();
        using var conn = new MySqlConnection(connectionString);
        conn.Open();
        using var cmd = new MySqlCommand("SELECT xml_data FROM finance_data_protection_keys", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(XElement.Parse(reader.GetString(0)));
        return list;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var conn = new MySqlConnection(connectionString);
        conn.Open();
        using var cmd = new MySqlCommand("INSERT INTO finance_data_protection_keys (friendly_name, xml_data) VALUES (@name, @xml)", conn);
        cmd.Parameters.AddWithValue("@name", friendlyName);
        cmd.Parameters.AddWithValue("@xml", element.ToString());
        cmd.ExecuteNonQuery();
    }
}
