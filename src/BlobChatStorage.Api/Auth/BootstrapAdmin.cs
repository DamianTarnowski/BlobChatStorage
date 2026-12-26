using System.ComponentModel.DataAnnotations;
using BlobChatStorage.Core.Models;
using Microsoft.AspNetCore.Identity;

namespace BlobChatStorage.Api.Auth;

internal sealed class BootstrapAdmin
{
    private readonly string _email;
    private readonly string _password;

    private BootstrapAdmin(string email, string password)
    {
        _email = email;
        _password = password;
    }

    public static BootstrapAdmin? Read(IConfiguration configuration)
    {
        var email = configuration["BootstrapAdmin:Email"]?.Trim();
        var password = configuration["BootstrapAdmin:Password"];
        if (string.IsNullOrEmpty(email) && string.IsNullOrEmpty(password)) return null;
        if (string.IsNullOrEmpty(email) || !new EmailAddressAttribute().IsValid(email) ||
            string.IsNullOrWhiteSpace(password))
            throw new StartupConfigurationException(
                "Provide both BootstrapAdmin:Email and BootstrapAdmin:Password or leave both unset.");
        return new(email, password);
    }

    // StartupDatabase owns the transaction for the role, user and assignment.
    internal static async Task EnsureAsync(IServiceProvider services, BootstrapAdmin? requested)
    {
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        if (!await roles.RoleExistsAsync(Roles.Admin))
            Check(await roles.CreateAsync(new IdentityRole(Roles.Admin)));

        if (requested is null) return;
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var existing = await users.FindByEmailAsync(requested._email);
        if (existing is not null)
        {
            if (!await users.IsInRoleAsync(existing, Roles.Admin))
                throw new StartupConfigurationException("BootstrapAdmin requires a new email address. No account was changed.");
            return;
        }

        if (await users.FindByNameAsync(requested._email) is not null)
            throw new StartupConfigurationException("BootstrapAdmin requires a new email address. No account was changed.");

        var account = new IdentityUser
        {
            UserName = requested._email, Email = requested._email, EmailConfirmed = true
        };
        Check(await users.CreateAsync(account, requested._password));
        Check(await users.AddToRoleAsync(account, Roles.Admin));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new StartupConfigurationException("Identity setup failed. " +
                string.Join(", ", result.Errors.Select(error => error.Code)));
    }
}
