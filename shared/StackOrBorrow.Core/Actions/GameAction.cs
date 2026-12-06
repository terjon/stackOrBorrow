using System.Text.Json.Serialization;

namespace StackOrBorrow.Core.Actions;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$actionType")]
[JsonDerivedType(typeof(DrawCardAction), "draw")]
[JsonDerivedType(typeof(CreateStackAction), "createStack")]
[JsonDerivedType(typeof(AddToStackAction), "addToStack")]
[JsonDerivedType(typeof(BorrowCardAction), "borrow")]
[JsonDerivedType(typeof(DiscardCardAction), "discard")]
public abstract record GameAction(string PlayerId);

public enum DrawSource
{
    DrawPile = 0,
    DiscardPile = 1
}

/// <summary>Draw a card from the draw pile or top of the discard pile.</summary>
public sealed record DrawCardAction(string PlayerId, DrawSource Source) : GameAction(PlayerId);

/// <summary>Lay down a new matched stack using cards of the same rank from the player's hand.</summary>
public sealed record CreateStackAction(string PlayerId, IReadOnlyList<string> CardIds) : GameAction(PlayerId);

/// <summary>Add one or more matching cards from hand onto one of the player's own stacks.</summary>
public sealed record AddToStackAction(string PlayerId, string TargetStackId, IReadOnlyList<string> CardIds) : GameAction(PlayerId);

/// <summary>
/// Borrow a card from an opponent's unlocked stack and pair it with a matching card from hand
/// (or add it to an existing stack of the same rank).
/// </summary>
public sealed record BorrowCardAction(
    string PlayerId,
    string SourcePlayerId,
    string SourceStackId,
    string? HandCardId = null,
    string? DestinationStackId = null) : GameAction(PlayerId);

/// <summary>Discard a card from hand to finish the current turn.</summary>
public sealed record DiscardCardAction(string PlayerId, string CardId) : GameAction(PlayerId);
