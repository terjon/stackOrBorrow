/*
 * File: TokenServiceTests.cs
 * Purpose: Unit tests validating JWT generation in TokenService for both guest sessions and registered player accounts.
 * Structure:
 *   - Tests verifying claims, issuer, audience, roles, and expiration for CreateGuestToken and CreateRegisteredToken
 *   - Configuration guard test ensuring missing Jwt:SigningKey throws InvalidOperationException
 */
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Services;
using Xunit;

namespace StackOrBorrow.Server.Tests;

public sealed class TokenServiceTests
{
    private const string TestIssuer = "StackOrBorrow.TestIssuer";
    private const string TestAudience = "StackOrBorrow.TestAudience";
    private const string TestSigningKey = "super-secret-cosmic-test-signing-key-at-least-32-bytes!";

    private static TokenService CreateTokenService(int lifetimeMinutes = 120)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = TestIssuer,
                ["Jwt:Audience"] = TestAudience,
                ["Jwt:SigningKey"] = TestSigningKey,
                ["Jwt:TokenLifetimeMinutes"] = lifetimeMinutes.ToString()
            })
            .Build();

        return new TokenService(config);
    }

    [Fact]
    public void CreateGuestToken_EncodesExpectedClaimsIssuerAudienceAndExpiration()
    {
        var service = CreateTokenService(lifetimeMinutes: 90);
        var before = DateTimeOffset.UtcNow;

        var response = service.CreateGuestToken("  Commander Nova  ");

        var after = DateTimeOffset.UtcNow;

        Assert.StartsWith("guest_", response.UserId);
        Assert.Equal("Commander Nova", response.DisplayName);
        Assert.True(response.IsGuest);
        Assert.Equal(["Guest"], response.Roles);
        Assert.False(string.IsNullOrWhiteSpace(response.AccessToken));

        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(response.AccessToken);

        Assert.Equal(TestIssuer, jwt.Issuer);
        Assert.Contains(TestAudience, jwt.Audiences);
        Assert.Equal(response.UserId, jwt.Subject);
        Assert.Equal("Commander Nova", jwt.Claims.First(c => c.Type == "display_name").Value);
        Assert.Equal("true", jwt.Claims.First(c => c.Type == "is_guest").Value);

        var roles = jwt.Claims
            .Where(c => c.Type == ClaimTypes.Role || c.Type == "role")
            .Select(c => c.Value)
            .ToList();
        Assert.Equal(["Guest"], roles);

        Assert.InRange(jwt.ValidTo, before.AddMinutes(89).UtcDateTime, after.AddMinutes(91).UtcDateTime);
        Assert.InRange(response.ExpiresAtUtc, before.AddMinutes(89), after.AddMinutes(91));
    }

    [Fact]
    public void CreateRegisteredToken_EncodesAccountIdentityAndAllRoles()
    {
        var service = CreateTokenService(lifetimeMinutes: 240);
        var account = new PlayerAccount
        {
            Id = "user-42",
            UserName = "admiral.vega",
            DisplayName = "Admiral Vega"
        };

        var before = DateTimeOffset.UtcNow;
        var response = service.CreateRegisteredToken(account, ["Admin", "Player"]);
        var after = DateTimeOffset.UtcNow;

        Assert.Equal("user-42", response.UserId);
        Assert.Equal("Admiral Vega", response.DisplayName);
        Assert.False(response.IsGuest);
        Assert.Equal(["Admin", "Player"], response.Roles);

        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(response.AccessToken);

        Assert.Equal(TestIssuer, jwt.Issuer);
        Assert.Contains(TestAudience, jwt.Audiences);
        Assert.Equal("user-42", jwt.Subject);
        Assert.Equal("user-42", jwt.Claims.First(c => c.Type == ClaimTypes.NameIdentifier).Value);
        Assert.Equal("admiral.vega", jwt.Claims.First(c => c.Type == ClaimTypes.Name).Value);
        Assert.Equal("Admiral Vega", jwt.Claims.First(c => c.Type == "display_name").Value);
        Assert.Equal("false", jwt.Claims.First(c => c.Type == "is_guest").Value);

        var roles = jwt.Claims
            .Where(c => c.Type == ClaimTypes.Role || c.Type == "role")
            .Select(c => c.Value)
            .ToList();
        Assert.Contains("Admin", roles);
        Assert.Contains("Player", roles);
        Assert.Equal(2, roles.Count);

        Assert.InRange(jwt.ValidTo, before.AddMinutes(239).UtcDateTime, after.AddMinutes(241).UtcDateTime);
    }

    [Fact]
    public void CreateGuestToken_WithoutSigningKey_ThrowsInvalidOperationException()
    {
        var config = new ConfigurationBuilder().Build();
        var service = new TokenService(config);

        Assert.Throws<InvalidOperationException>(() => service.CreateGuestToken("Commander Nova"));
    }
}
