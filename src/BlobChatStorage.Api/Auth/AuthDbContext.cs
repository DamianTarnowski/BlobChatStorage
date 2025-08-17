using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace BlobChatStorage.Api.Auth;

public class AuthDbContext : IdentityDbContext<IdentityUser, IdentityRole, string>
{
    public AuthDbContext(DbContextOptions<AuthDbContext> options) : base(options)
    {
    }

    public DbSet<UserChatAccess> UserChatAccesses => Set<UserChatAccess>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        // Drobne dopasowania długości kolumn dla kompatybilności z Postgres
        builder.Entity<IdentityUser>(b =>
        {
            b.Property(u => u.UserName).HasMaxLength(256);
            b.Property(u => u.NormalizedUserName).HasMaxLength(256);
            b.Property(u => u.Email).HasMaxLength(256);
            b.Property(u => u.NormalizedEmail).HasMaxLength(256);
        });
        builder.Entity<UserChatAccess>(b =>
        {
            b.HasKey(x => new { x.UserId, x.ChatId });
            b.Property(x => x.UserId).HasMaxLength(64);
            b.Property(x => x.ChatId).HasMaxLength(128);
            b.HasIndex(x => x.ChatId);
        });
    }
}


