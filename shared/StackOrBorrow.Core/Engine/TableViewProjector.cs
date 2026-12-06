/*
 * File: TableViewProjector.cs
 * Purpose: Projects authoritative server-side TableState into a redacted ClientTableView to prevent leaking hidden deck or vault cards.
 * Structure:
 *   - TableViewProjector.Project: Maps commanders to CommanderPublicView and exposes only the top card's SensorPing and deck count
 */
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Engine;

/// <summary>
/// Projects an authoritative server-side TableState into a redacted ClientTableView.
/// Guarantees that no face-down DeepSpaceDeck front suits or WarpVault card suits leak to clients.
/// </summary>
public static class TableViewProjector
{
    public static ClientTableView Project(TableState state)
    {
        var publicCommanders = state.Commanders
            .Select(c => new CommanderPublicView(
                PlayerId: c.PlayerId,
                DisplayName: c.DisplayName,
                SectorBay: c.SectorBay,
                WarpVaultCount: c.WarpVaultCount,
                IsConnected: c.IsConnected,
                IsBot: c.IsBot))
            .ToList();

        return new ClientTableView(
            GameId: state.GameId,
            Commanders: publicCommanders,
            CurrentCommanderIndex: state.CurrentCommanderIndex,
            Phase: state.Phase,
            TopCardSensorPing: state.TopDeckCard?.BackPing,
            DeepSpaceDeckCount: state.DeepSpaceDeck.Count,
            TurnNumber: state.TurnNumber,
            Rules: state.Rules,
            WinningVaultTarget: state.WinningVaultTarget,
            DuelChainPiracyActive: state.DuelChainPiracyActive,
            LastRevealedCard: state.LastRevealedCard,
            WinnerPlayerId: state.WinnerPlayerId,
            IsDraw: state.IsDraw);
    }
}
