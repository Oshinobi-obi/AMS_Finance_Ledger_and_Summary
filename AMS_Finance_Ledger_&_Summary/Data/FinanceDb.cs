// The Finance site uses the same database as e-SRS and e-PINS (db64557 on MonsterASP).
// Only the user accounts are mapped here. Everything else is read with plain SQL in LedgerData,
// so this site doesn't depend on e-PINS's whole data model.

using Microsoft.EntityFrameworkCore;

namespace AMS_Finance.Data;

public sealed class FinanceUser
{
    public uint UserId { get; set; }
    public string Username { get; set; } = "";
    public string FullName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "";
    public bool IsActive { get; set; }
    public bool RequirePasswordChange { get; set; }
    public int FailedLoginAttempts { get; set; }
    public DateTime? LockedUntil { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public string Name => string.IsNullOrWhiteSpace(DisplayName) ? FullName : DisplayName;
    /// Finance accounts, and AMS Super Admins so AMS can check the site.
    public bool MaySignIn => Role is "Finance" or "SuperAdmin";
}

public sealed class FinanceDb(DbContextOptions<FinanceDb> options) : DbContext(options)
{
    public DbSet<FinanceUser> Users => Set<FinanceUser>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<FinanceUser>(e =>
        {
            e.ToTable("users");
            e.HasKey(u => u.UserId);
            e.Property(u => u.UserId).HasColumnName("user_id");
            e.Property(u => u.Username).HasColumnName("username");
            e.Property(u => u.FullName).HasColumnName("full_name");
            e.Property(u => u.DisplayName).HasColumnName("display_name");
            e.Property(u => u.PasswordHash).HasColumnName("password_hash");
            e.Property(u => u.Role).HasColumnName("role");
            e.Property(u => u.IsActive).HasColumnName("is_active");
            e.Property(u => u.RequirePasswordChange).HasColumnName("require_password_change");
            e.Property(u => u.FailedLoginAttempts).HasColumnName("failed_login_attempts");
            e.Property(u => u.LockedUntil).HasColumnName("locked_until");
            e.Property(u => u.LastLoginAt).HasColumnName("last_login_at");
            e.Property(u => u.UpdatedAt).HasColumnName("updated_at");
            e.Ignore(u => u.Name);
            e.Ignore(u => u.MaySignIn);
        });
    }
}
