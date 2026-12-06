using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Client.App.Services;

public sealed record MovePreviewSnapshot(
    bool IsMyTurn,
    TurnPhase Phase,
    bool CanDrawFromDeck,
    bool CanDrawFromDiscard,
    IReadOnlyList<CreateStackAction> LegalNewStacks,
    IReadOnlyList<AddToStackAction> LegalStackExtensions,
    IReadOnlyList<BorrowCardAction> LegalBorrows,
    IReadOnlyList<DiscardCardAction> LegalDiscards,
    IReadOnlySet<string> HighlightedHandCardIds,
    IReadOnlySet<string> ExtendableOwnStackIds,
    IReadOnlySet<string> BorrowableOpponentStackIds)
{
    public static MovePreviewSnapshot Empty(TurnPhase phase = TurnPhase.WaitingForPlayers) =>
        new(
            IsMyTurn: false,
            Phase: phase,
            CanDrawFromDeck: false,
            CanDrawFromDiscard: false,
            LegalNewStacks: Array.Empty<CreateStackAction>(),
            LegalStackExtensions: Array.Empty<AddToStackAction>(),
            LegalBorrows: Array.Empty<BorrowCardAction>(),
            LegalDiscards: Array.Empty<DiscardCardAction>(),
            HighlightedHandCardIds: new HashSet<string>(StringComparer.Ordinal),
            ExtendableOwnStackIds: new HashSet<string>(StringComparer.Ordinal),
            BorrowableOpponentStackIds: new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>
/// Wraps <see cref="IStackOrBorrowEngine"/> locally on the client to highlight legal stacks,
/// stack extensions, and opponent borrowable stacks in real time.
/// </summary>
public sealed class LocalMovePreviewService(IStackOrBorrowEngine engine)
{
    public MovePreviewSnapshot ComputePreview(TableState? state, string playerId)
    {
        if (state is null || string.IsNullOrWhiteSpace(playerId))
        {
            return MovePreviewSnapshot.Empty();
        }

        var isMyTurn = state.Phase != TurnPhase.GameOver
            && string.Equals(state.CurrentPlayer.PlayerId, playerId, StringComparison.Ordinal);

        if (!isMyTurn)
        {
            return MovePreviewSnapshot.Empty(state.Phase);
        }

        var legalActions = engine.GetLegalActions(state, playerId);

        var draws = legalActions.OfType<DrawCardAction>().ToList();
        var newStacks = legalActions.OfType<CreateStackAction>().ToList();
        var extensions = legalActions.OfType<AddToStackAction>().ToList();
        var borrows = legalActions.OfType<BorrowCardAction>().ToList();
        var discards = legalActions.OfType<DiscardCardAction>().ToList();

        var highlightedHandCards = new HashSet<string>(StringComparer.Ordinal);
        foreach (var create in newStacks)
        {
            foreach (var cardId in create.CardIds)
            {
                highlightedHandCards.Add(cardId);
            }
        }

        foreach (var ext in extensions)
        {
            foreach (var cardId in ext.CardIds)
            {
                highlightedHandCards.Add(cardId);
            }
        }

        foreach (var borrow in borrows)
        {
            if (!string.IsNullOrWhiteSpace(borrow.HandCardId))
            {
                highlightedHandCards.Add(borrow.HandCardId);
            }
        }

        var extendableStacks = extensions
            .Select(e => e.TargetStackId)
            .ToHashSet(StringComparer.Ordinal);

        var borrowableStacks = borrows
            .Select(b => b.SourceStackId)
            .ToHashSet(StringComparer.Ordinal);

        return new MovePreviewSnapshot(
            IsMyTurn: true,
            Phase: state.Phase,
            CanDrawFromDeck: draws.Any(d => d.Source == DrawSource.DrawPile),
            CanDrawFromDiscard: draws.Any(d => d.Source == DrawSource.DiscardPile),
            LegalNewStacks: newStacks,
            LegalStackExtensions: extensions,
            LegalBorrows: borrows,
            LegalDiscards: discards,
            HighlightedHandCardIds: highlightedHandCards,
            ExtendableOwnStackIds: extendableStacks,
            BorrowableOpponentStackIds: borrowableStacks);
    }

    public bool IsCardHighlighted(MovePreviewSnapshot preview, string cardId) =>
        preview.HighlightedHandCardIds.Contains(cardId);

    public bool IsStackBorrowable(MovePreviewSnapshot preview, string stackId) =>
        preview.BorrowableOpponentStackIds.Contains(stackId);

    public bool IsStackExtendable(MovePreviewSnapshot preview, string stackId) =>
        preview.ExtendableOwnStackIds.Contains(stackId);

    public IReadOnlyList<BorrowCardAction> GetBorrowsForStack(MovePreviewSnapshot preview, string sourceStackId) =>
        preview.LegalBorrows
            .Where(b => string.Equals(b.SourceStackId, sourceStackId, StringComparison.Ordinal))
            .ToList();
}
