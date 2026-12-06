/*
 * File: TableState.cs
 * Purpose: Defines the authoritative server-side table state alongside the anti-cheat redacted client snapshot models.
 * Structure:
 *   - TableState: Full server-side match state including the hidden DeepSpaceDeck and commander WarpVaults
 *   - CommanderPublicView: Redacted per-commander view showing face-up SectorBay and WarpVaultCount only
 *   - ClientTableView: Network-safe table snapshot exposing only the top card's SensorPing and deck count
 */
namespace StackOrBorrow.Core.Models;

/// <summary>
/// Full authoritative game state maintained exclusively on the server (or local practice engine).
/// Must NEVER be sent directly over the network to multiplayer clients; project via TableViewProjector.
/// </summary>
public sealed record TableState(
    string GameId,
    IReadOnlyList<CommanderSeat> Commanders,
    int CurrentCommanderIndex,
    TurnPhase Phase,
    IReadOnlyList<TelemetryCard> DeepSpaceDeck,
    int TurnNumber,
    CosmicRuleOptions Rules,
    TelemetryCard? LastRevealedCard = null,
    string? WinnerPlayerId = null,
    bool IsDraw = false)
{
    public CommanderSeat CurrentCommander => Commanders[CurrentCommanderIndex];
    public TelemetryCard? TopDeckCard => DeepSpaceDeck.Count > 0 ? DeepSpaceDeck[0] : null;
    public int WinningVaultTarget => Rules.GetWinningVaultCount(Commanders.Count);
    public bool DuelChainPiracyActive => Rules.IsDuelChainPiracyEnabled(Commanders.Count);
}

/// <summary>
/// Redacted public view of a commander sent to clients:
/// Sector Bay is face-up, while Warp Vault only exposes total card count (encrypted).
/// </summary>
public sealed record CommanderPublicView(
    string PlayerId,
    string DisplayName,
    IReadOnlyList<SectorStack> SectorBay,
    int WarpVaultCount,
    bool IsConnected,
    bool IsBot)
{
    public int SectorBayCardCount => SectorBay.Sum(s => s.Count);

    public SectorStack? GetStack(StellarSuit suit) =>
        SectorBay.FirstOrDefault(s => s.Suit == suit);

    public bool HasSuitInSectorBay(StellarSuit suit) =>
        SectorBay.Any(s => s.Suit == suit && s.Count > 0);
}

/// <summary>
/// Anti-cheat redacted snapshot transmitted to clients over SignalR.
/// Exposes only the top card's 3-ring SensorPing (never its FrontSuit) and encrypted WarpVaultCount.
/// </summary>
public sealed record ClientTableView(
    string GameId,
    IReadOnlyList<CommanderPublicView> Commanders,
    int CurrentCommanderIndex,
    TurnPhase Phase,
    SensorPing? TopCardSensorPing,
    int DeepSpaceDeckCount,
    int TurnNumber,
    CosmicRuleOptions Rules,
    int WinningVaultTarget,
    bool DuelChainPiracyActive,
    TelemetryCard? LastRevealedCard = null,
    string? WinnerPlayerId = null,
    bool IsDraw = false)
{
    public CommanderPublicView CurrentCommander => Commanders[CurrentCommanderIndex];
}
