using System.Text.Json.Serialization;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Events;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$eventType")]
[JsonDerivedType(typeof(CardDrawnEvent), "cardDrawn")]
[JsonDerivedType(typeof(StackCreatedEvent), "stackCreated")]
[JsonDerivedType(typeof(StackExtendedEvent), "stackExtended")]
[JsonDerivedType(typeof(CardBorrowedEvent), "cardBorrowed")]
[JsonDerivedType(typeof(StackLockedEvent), "stackLocked")]
[JsonDerivedType(typeof(CardDiscardedEvent), "cardDiscarded")]
[JsonDerivedType(typeof(TurnAdvancedEvent), "turnAdvanced")]
[JsonDerivedType(typeof(GameWonEvent), "gameWon")]
public abstract record GameEvent(DateTimeOffset OccurredAtUtc);

public sealed record CardDrawnEvent(string PlayerId, Card Card, DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);
public sealed record StackCreatedEvent(string PlayerId, MatchedStack Stack, DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);
public sealed record StackExtendedEvent(string PlayerId, string StackId, IReadOnlyList<Card> AddedCards, DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);
public sealed record CardBorrowedEvent(string BorrowerPlayerId, string VictimPlayerId, string SourceStackId, Card BorrowedCard, DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);
public sealed record StackLockedEvent(string PlayerId, string StackId, CardRank Rank, DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);
public sealed record CardDiscardedEvent(string PlayerId, Card Card, DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);
public sealed record TurnAdvancedEvent(string NextPlayerId, int TurnNumber, DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);
public sealed record GameWonEvent(string WinnerPlayerId, int WinningScore, DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);
