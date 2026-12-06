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
