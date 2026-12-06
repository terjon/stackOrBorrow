/*
 * File: AuthController.cs
 * Purpose: Authentication REST API controller handling player registration, credential login, and guest session issuance.
 * Structure:
 *   - POST /api/auth/register creating a PlayerAccount via ASP.NET Core Identity and issuing a JWT
 *   - POST /api/auth/login validating credentials and active ban status before issuing a JWT
 *   - POST /api/auth/guest issuing ephemeral guest session tokens via TokenService
 */
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using StackOrBorrow.Contracts.Auth;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Services;

namespace StackOrBorrow.Server.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class AuthController : ControllerBase
{
    private readonly UserManager<PlayerAccount> _userManager;
    private readonly TokenService _tokenService;

    public AuthController(UserManager<PlayerAccount> userManager, TokenService tokenService)
    {
        _userManager = userManager;
        _tokenService = tokenService;
    }

    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register([FromBody] RegisterRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new { error = "Username and password are required." });
        }

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName)
            ? request.Username.Trim()
            : request.DisplayName.Trim();

        var account = new PlayerAccount
        {
            UserName = request.Username.Trim(),
            Email = request.Email.Trim(),
            DisplayName = displayName,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastSeenUtc = DateTimeOffset.UtcNow
        };

        var result = await _userManager.CreateAsync(account, request.Password);
        if (!result.Succeeded)
        {
            return BadRequest(new { errors = result.Errors.Select(e => e.Description) });
        }

        await _userManager.AddToRoleAsync(account, "Player");
        var roles = await _userManager.GetRolesAsync(account);
        return Ok(_tokenService.CreateRegisteredToken(account, roles));
    }

    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login([FromBody] LoginRequest request)
    {
        var account = await _userManager.FindByNameAsync(request.Username.Trim());
        if (account is null || !await _userManager.CheckPasswordAsync(account, request.Password))
        {
            return Unauthorized(new { error = "Invalid username or password." });
        }

        if (account.IsBanned && (account.BannedUntilUtc is null || account.BannedUntilUtc > DateTimeOffset.UtcNow))
        {
            return Forbid();
        }

        account.LastSeenUtc = DateTimeOffset.UtcNow;
        await _userManager.UpdateAsync(account);

        var roles = await _userManager.GetRolesAsync(account);
        return Ok(_tokenService.CreateRegisteredToken(account, roles));
    }

    [HttpPost("guest")]
    public ActionResult<AuthResponse> CreateGuestSession([FromBody] GuestSessionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DisplayName))
        {
            return BadRequest(new { error = "DisplayName is required for guest sessions." });
        }

        return Ok(_tokenService.CreateGuestToken(request.DisplayName));
    }
}
