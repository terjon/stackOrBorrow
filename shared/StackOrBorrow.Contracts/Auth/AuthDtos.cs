/*
 * File: AuthDtos.cs
 * Purpose: Defines shared authentication request and response DTOs for player registration, login, and guest sessions.
 * Structure:
 *   - RegisterRequest, LoginRequest, GuestSessionRequest: Credential and guest session payloads
 *   - AuthResponse: Issued access token, expiration, guest flag, and role list
 */
namespace StackOrBorrow.Contracts.Auth;

public sealed record RegisterRequest(string Username, string Email, string Password, string DisplayName);
public sealed record LoginRequest(string Username, string Password);
public sealed record GuestSessionRequest(string DisplayName);

public sealed record AuthResponse(
    string UserId,
    string DisplayName,
    string AccessToken,
    DateTimeOffset ExpiresAtUtc,
    bool IsGuest,
    IReadOnlyList<string> Roles);
