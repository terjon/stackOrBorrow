/*
 * File: PlayerAccount.cs
 * Purpose: ASP.NET Core Identity user entity extending IdentityUser with Stack Or Borrow player profile and moderation state.
 * Structure:
 *   - Profile/activity fields (DisplayName, CreatedAtUtc, LastSeenUtc)
 *   - Moderation flags and expirations (IsMuted, MutedUntilUtc, IsBanned, BannedUntilUtc, BanReason)
 */
using Microsoft.AspNetCore.Identity;

namespace StackOrBorrow.Server.Api.Data.Entities;

public class PlayerAccount : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSeenUtc { get; set; }
    public bool IsMuted { get; set; }
    public DateTimeOffset? MutedUntilUtc { get; set; }
    public bool IsBanned { get; set; }
    public DateTimeOffset? BannedUntilUtc { get; set; }
    public string? BanReason { get; set; }
}
