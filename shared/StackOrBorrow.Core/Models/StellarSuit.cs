/*
 * File: StellarSuit.cs
 * Purpose: Defines the celestial suit taxonomy, 3-ring Sensor Ping back-face model, and two-sided TelemetryCard record.
 * Structure:
 *   - StellarSuit: Enum of the 7 celestial object suits used across Stellar Mantis decks
 *   - SensorPing: 3-suit back-face orbital ring readout with membership lookup
 *   - TelemetryCard: Two-sided card pairing a FrontSuit with its guaranteed-consistent BackPing
 */
namespace StackOrBorrow.Core.Models;

public enum StellarSuit
{
    RedGiant = 0,
    SolarFlare = 1,
    MainSequenceStar = 2,
    EmeraldNebula = 3,
    BlueSupergiant = 4,
    Quasar = 5,
    Pulsar = 6
}

/// <summary>
/// The 3 colored orbital rings displayed on the back of every Telemetry Card.
/// The card's front celestial object is guaranteed to belong to one of these 3 suits.
/// </summary>
public sealed record SensorPing(StellarSuit Suit1, StellarSuit Suit2, StellarSuit Suit3)
{
    public IReadOnlyList<StellarSuit> Suits => [Suit1, Suit2, Suit3];

    public bool Contains(StellarSuit suit) =>
        Suit1 == suit || Suit2 == suit || Suit3 == suit;
}

/// <summary>
/// A two-sided Stellar Mantis Telemetry Card:
/// Front = Scanner Readout (single celestial object suit),
/// Back = Sensor Ping (3 orbital ring suits guaranteed to include FrontSuit).
/// </summary>
public sealed record TelemetryCard(string CardId, StellarSuit FrontSuit, SensorPing BackPing)
{
    public bool IsConsistent => BackPing.Contains(FrontSuit);
}
