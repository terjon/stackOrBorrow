/*
 * File: GameEvent.cs
 * Purpose: Defines the polymorphic domain event records emitted by the Stellar Mantis engine during turn resolution.
 * Structure:
 *   - GameEvent: Polymorphic JSON base record keyed by "$eventType"
 *   - Maneuver events: CardRevealedEvent, CardsVaultedEvent, HarvestMissedEvent, CardsPiratedEvent, RaidFailedEvent
 *   - Turn and match lifecycle events: ExtraTurnGrantedEvent, TurnAdvancedEvent, DeckDepletedEvent, GameWonEvent
 */
using System.Text.Json.Serialization;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Events;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$eventType")]
[JsonDerivedType(typeof(CardRevealedEvent), "cardRevealed")]
[JsonDerivedType(typeof(CardsVaultedEvent), "cardsVaulted")]
[JsonDerivedType(typeof(HarvestMissedEvent), "harvestMissed")]
[JsonDerivedType(typeof(CardsPiratedEvent), "cardsPirated")]
[JsonDerivedType(typeof(RaidFailedEvent), "raidFailed")]
[JsonDerivedType(typeof(ExtraTurnGrantedEvent), "extraTurnGranted")]
[JsonDerivedType(typeof(TurnAdvancedEvent), "turnAdvanced")]
[JsonDerivedType(typeof(DeckDepletedEvent), "deckDepleted")]
[JsonDerivedType(typeof(GameWonEvent), "gameWon")]
public abstract record GameEvent(DateTimeOffset OccurredAtUtc);

public sealed record CardRevealedEvent(
    string ActingPlayerId,
    string TargetSectorPlayerId,
    TelemetryCard RevealedCard,
    DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);

public sealed record CardsVaultedEvent(
    string PlayerId,
    StellarSuit Suit,
    int VaultedCardCount,
    int NewTotalVaultCount,
    DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);

public sealed record HarvestMissedEvent(
    string PlayerId,
    TelemetryCard AddedCard,
    DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);

public sealed record CardsPiratedEvent(
    string RaiderPlayerId,
    string VictimPlayerId,
    StellarSuit Suit,
    int StolenCardCount,
    DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);

public sealed record RaidFailedEvent(
    string RaiderPlayerId,
    string TargetPlayerId,
    TelemetryCard SalvageCard,
    StellarSuit? CalledSuit,
    DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);

public sealed record ExtraTurnGrantedEvent(
    string PlayerId,
    string Reason,
    DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);

public sealed record TurnAdvancedEvent(
    string NextPlayerId,
    int TurnNumber,
    DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);

public sealed record DeckDepletedEvent(
    string? WinnerPlayerId,
    bool IsDraw,
    DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);

public sealed record GameWonEvent(
    string? WinnerPlayerId,
    int WinningVaultCount,
    bool IsDraw,
    DateTimeOffset OccurredAtUtc) : GameEvent(OccurredAtUtc);
