using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AmneziaGeo.Server.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// Binds a one-time password change to the account that signed in.
/// </summary>
public sealed class PasswordChangeTokens : IUserTwoFactorTokenProvider<AppUser>
{
    private const string Provider = nameof(PasswordChangeTokens);
    private readonly AppDbContext _db;
    private readonly AuthOptions _options;
    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public PasswordChangeTokens(
        AppDbContext db,
        AuthOptions options,
        TimeProvider? time = null)
    {
        _db = db;
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<AppUser> manager, AppUser user) =>
        Task.FromResult(false);

    public async Task<string> GenerateAsync(
        string purpose,
        UserManager<AppUser> manager,
        AppUser user)
    {
        if (purpose != UserManager<AppUser>.ResetPasswordTokenPurpose || !user.MustChangePassword || !user.IsEnabled)
        {
            throw new InvalidOperationException("A temporary password is required.");
        }

        var now = _time.GetUtcNow();
        var cutoff = Timestamp(now);
        await Tokens(user).Where(item => item.Value!.CompareTo(cutoff) <= 0).ExecuteDeleteAsync().ConfigureAwait(false);

        var token = RandomNumberGenerator.GetHexString(64);
        var lifetime = _options.AccessDuration(true);
        var expires = now.Add(lifetime);
        var grant = new IdentityUserToken<long>
        {
            UserId = user.Id,
            LoginProvider = Provider,
            Name = Fingerprint(token, user),
            Value = Timestamp(expires),
        };
        _db.UserTokens.Add(grant);
        await _db.SaveChangesAsync().ConfigureAwait(false);

        return token;
    }

    public async Task<bool> ValidateAsync(
        string purpose,
        string token,
        UserManager<AppUser> manager,
        AppUser user)
    {
        if (purpose != UserManager<AppUser>.ResetPasswordTokenPurpose || !user.IsEnabled)
        {
            return false;
        }

        var consumed = await Pending(token, user).ExecuteDeleteAsync().ConfigureAwait(false);
        return consumed == 1;
    }

    public Task<bool> IsPendingAsync(string token, AppUser user, CancellationToken ct) =>
        Pending(token, user).AnyAsync(ct);

    public Task RevokeAsync(string token, AppUser user, CancellationToken ct) =>
        Pending(token, user).ExecuteDeleteAsync(ct);

    private IQueryable<IdentityUserToken<long>> Tokens(AppUser user) =>
        _db.UserTokens.Where(item => item.UserId == user.Id && item.LoginProvider == Provider);

    private IQueryable<IdentityUserToken<long>> Pending(string token, AppUser user)
    {
        var name = Fingerprint(token, user);
        var now = _time.GetUtcNow();
        var cutoff = Timestamp(now);

        return Tokens(user).Where(item => item.Name == name && item.Value!.CompareTo(cutoff) > 0);
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.UtcTicks.ToString("D19", CultureInfo.InvariantCulture);

    private static string Fingerprint(string token, AppUser user)
    {
        var binding = token + user.SecurityStamp;
        var bytes = Encoding.UTF8.GetBytes(binding);
        var hash = SHA256.HashData(bytes);

        return Convert.ToHexString(hash);
    }
}
