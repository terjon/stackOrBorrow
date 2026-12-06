/*
 * File: DeepSpaceDeckBuilder.cs
 * Purpose: Builds and shuffles the exact combinatorial Telemetry Card decks for Standard105 and EscapePod60 editions.
 * Structure:
 *   - DeepSpaceDeckBuilder.GetSuitsForEdition: Returns the active StellarSuit set for a DeckEdition
 *   - DeepSpaceDeckBuilder.CreateDeck: Generates all C(N,3) Sensor Ping combinations x 3 cards each
 *   - DeepSpaceDeckBuilder.Shuffle: Fisher-Yates shuffle supporting optional deterministic seeds
 */
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Engine;

/// <summary>
/// Constructs the exact combinatorial Stellar Mantis Telemetry Card decks:
/// - Standard105: C(7,3) = 35 unique 3-suit Sensor Pings x 3 cards each = 105 cards (15 per suit).
/// - EscapePod60: C(6,3) = 20 unique 3-suit Sensor Pings x 3 cards each = 60 cards (10 per suit).
/// </summary>
public static class DeepSpaceDeckBuilder
{
    public static IReadOnlyList<StellarSuit> GetSuitsForEdition(DeckEdition edition) =>
        edition switch
        {
            DeckEdition.Standard105 =>
            [
                StellarSuit.RedGiant,
                StellarSuit.SolarFlare,
                StellarSuit.MainSequenceStar,
                StellarSuit.EmeraldNebula,
                StellarSuit.BlueSupergiant,
                StellarSuit.Quasar,
                StellarSuit.Pulsar
            ],
            DeckEdition.EscapePod60 =>
            [
                StellarSuit.RedGiant,
                StellarSuit.SolarFlare,
                StellarSuit.MainSequenceStar,
                StellarSuit.EmeraldNebula,
                StellarSuit.BlueSupergiant,
                StellarSuit.Quasar
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(edition), edition, "Unsupported deck edition.")
        };

    public static List<TelemetryCard> CreateDeck(DeckEdition edition = DeckEdition.Standard105)
    {
        var suits = GetSuitsForEdition(edition);
        var cards = new List<TelemetryCard>(edition == DeckEdition.Standard105 ? 105 : 60);
        var index = 1;

        for (var i = 0; i < suits.Count - 2; i++)
        {
            for (var j = i + 1; j < suits.Count - 1; j++)
            {
                for (var k = j + 1; k < suits.Count; k++)
                {
                    var ping = new SensorPing(suits[i], suits[j], suits[k]);
                    cards.Add(new TelemetryCard($"TC-{index++:D3}", suits[i], ping));
                    cards.Add(new TelemetryCard($"TC-{index++:D3}", suits[j], ping));
                    cards.Add(new TelemetryCard($"TC-{index++:D3}", suits[k], ping));
                }
            }
        }

        return cards;
    }

    public static List<TelemetryCard> Shuffle(IEnumerable<TelemetryCard> cards, int? seed = null)
    {
        var list = cards.ToList();
        var rng = seed.HasValue ? new Random(seed.Value) : Random.Shared;

        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }
}
