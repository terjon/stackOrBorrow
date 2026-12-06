/*
 * File: CommanderSeat.cs
 * Purpose: Defines commander state models, deck/turn enums, and configurable rule options for Stellar Mantis matches.
 * Structure:
 *   - SectorStack & CommanderSeat: Face-up suit stacks and authoritative commander state with hidden WarpVault
 *   - TurnPhase & DeckEdition: Match turn phase and Standard105 / EscapePod60 edition enums
 *   - CosmicRuleOptions: Player limits, initial deal size, victory threshold, duel chain piracy, and Hardcore Telemetry flags
 */
namespace StackOrBorrow.Core.Models;

/// <summary>
/// A commander's face-up stack of matching celestial objects in their Sector Bay.
/// </summary>
public sealed record SectorStack(
    StellarSuit Suit,
    IReadOnlyList<TelemetryCard> Cards)
{
    public int Count => Cards.Count;
}

/// <summary>
/// Authoritative server-side state for a commander at the table.
/// WarpVault contents are kept face-down and never exposed to clients.
/// </summary>
public sealed record CommanderSeat(
    string PlayerId,
    string DisplayName,
    IReadOnlyList<SectorStack> SectorBay,
    IReadOnlyList<TelemetryCard> WarpVault,
    bool IsConnected = true,
    bool IsBot = false)
{
    public int WarpVaultCount => WarpVault.Count;
    public int SectorBayCardCount => SectorBay.Sum(s => s.Count);

    public SectorStack? GetStack(StellarSuit suit) =>
        SectorBay.FirstOrDefault(s => s.Suit == suit);

    public bool HasSuitInSectorBay(StellarSuit suit) =>
        SectorBay.Any(s => s.Suit == suit && s.Count > 0);
}

public enum TurnPhase
{
    WaitingForPlayers = 0,
    AwaitingManeuver = 1,
    GameOver = 2
}

public enum DeckEdition
{
    /// <summary>105 Telemetry Cards: 7 stellar suits x 15 cards each (2-6 players).</summary>
    Standard105 = 0,

    /// <summary>60 Telemetry Cards: 6 stellar suits x 10 cards each (2-4 players).</summary>
    EscapePod60 = 1
}

public sealed record CosmicRuleOptions(
    DeckEdition Edition = DeckEdition.Standard105,
    int MinPlayers = 2,
    int MaxPlayers = 6,
    int InitialSectorCards = 4,
    int? WinningVaultCountOverride = null,
    bool? EnableDuelChainPiracyOverride = null,
    bool HardcoreTelemetry = false)
{
    public int EffectiveMaxPlayers => Edition == DeckEdition.EscapePod60
        ? Math.Min(MaxPlayers, 4)
        : Math.Min(MaxPlayers, 6);

    public int GetWinningVaultCount(int playerCount) =>
        WinningVaultCountOverride ?? (playerCount == 2 ? 15 : 10);

    public bool IsDuelChainPiracyEnabled(int playerCount) =>
        EnableDuelChainPiracyOverride ?? (playerCount == 2);
}
