/*
 * File: TokenService.cs
 * Purpose: Generates signed HMAC-SHA256 JWT access tokens for registered player accounts and ephemeral guest sessions.
 * Structure:
 *   - CreateRegisteredToken and CreateGuestToken entry points
 *   - Internal CreateToken helper assembling identity/role claims and signing tokens using Jwt configuration
 */
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using StackOrBorrow.Contracts.Auth;
using StackOrBorrow.Server.Api.Data.Entities;

namespace StackOrBorrow.Server.Api.Services;

public sealed class TokenService
{
    private readonly IConfiguration _configuration;

    public TokenService(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public AuthResponse CreateRegisteredToken(PlayerAccount account, IList<string> roles)
    {
        return CreateToken(
            userId: account.Id,
            username: account.UserName ?? account.Id,
            displayName: account.DisplayName,
            isGuest: false,
            roles: roles.ToList());
    }

    public AuthResponse CreateGuestToken(string displayName)
    {
        var guestId = $"guest_{Guid.NewGuid():N}";
        return CreateToken(
            userId: guestId,
            username: guestId,
            displayName: displayName.Trim(),
            isGuest: true,
            roles: ["Guest"]);
    }

    private AuthResponse CreateToken(
        string userId,
        string username,
        string displayName,
        bool isGuest,
        IReadOnlyList<string> roles)
    {
        var issuer = _configuration["Jwt:Issuer"] ?? "StackOrBorrow.Server";
        var audience = _configuration["Jwt:Audience"] ?? "StackOrBorrow.Clients";
        var signingKey = _configuration["Jwt:SigningKey"]
            ?? throw new InvalidOperationException("Jwt:SigningKey is not configured.");
        var lifetimeMinutes = _configuration.GetValue<int?>("Jwt:TokenLifetimeMinutes") ?? 480;

        var expiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(lifetimeMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Name, username),
            new("display_name", displayName),
            new("is_guest", isGuest ? "true" : "false")
        };

        foreach (var role in roles)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: expiresAtUtc.UtcDateTime,
            signingCredentials: credentials);

        var accessToken = new JwtSecurityTokenHandler().WriteToken(token);

        return new AuthResponse(
            userId,
            displayName,
            accessToken,
            expiresAtUtc,
            isGuest,
            roles);
    }
}
