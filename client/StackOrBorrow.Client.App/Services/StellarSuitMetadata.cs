/*
 * File: StellarSuitMetadata.cs
 * Purpose: Centralizes visual metadata (display names, SVG sprite symbol IDs, colorblind-accessible short codes, and color hexes) for all seven Stellar Mantis suits and UI icons.
 * Structure:
 *   - StellarSuitInfo record describing a single celestial suit's visual attributes and AtlasHref
 *   - StellarSuitMetadata static registry providing Get(StellarSuit), All suits collection, and shared icon symbol href constants
 */
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Client.App.Services;

public sealed record StellarSuitInfo(
    StellarSuit Suit,
    string DisplayName,
    string SymbolId,
    string PrimaryHex,
    string AccentHex,
    string ShortCode)
{
    public string AtlasHref => $"#{SymbolId}";
}

public static class StellarSuitMetadata
{
    public const string AtlasPath = "svg/stellar-atlas.svg";
    public const string WarpVaultIconHref = "#icon-warp-vault";
    public const string TractorBeamIconHref = "#icon-tractor-beam";

    private static readonly IReadOnlyDictionary<StellarSuit, StellarSuitInfo> SuitMap =
        new Dictionary<StellarSuit, StellarSuitInfo>
        {
            [StellarSuit.RedGiant] = new(
                StellarSuit.RedGiant,
                "Red Giant",
                "suit-redgiant",
                "#EF4444",
                "#FCA5A5",
                "RG"),
            [StellarSuit.SolarFlare] = new(
                StellarSuit.SolarFlare,
                "Solar Flare",
                "suit-solarflare",
                "#F97316",
                "#FDBA74",
                "SF"),
            [StellarSuit.MainSequenceStar] = new(
                StellarSuit.MainSequenceStar,
                "Main Sequence Star",
                "suit-mainsequencestar",
                "#EAB308",
                "#FEF08A",
                "MS"),
            [StellarSuit.EmeraldNebula] = new(
                StellarSuit.EmeraldNebula,
                "Emerald Nebula",
                "suit-emeraldnebula",
                "#10B981",
                "#6EE7B7",
                "EN"),
            [StellarSuit.BlueSupergiant] = new(
                StellarSuit.BlueSupergiant,
                "Blue Supergiant",
                "suit-bluesupergiant",
                "#3B82F6",
                "#93C5FD",
                "BS"),
            [StellarSuit.Quasar] = new(
                StellarSuit.Quasar,
                "Quasar",
                "suit-quasar",
                "#8B5CF6",
                "#C4B5FD",
                "QS"),
            [StellarSuit.Pulsar] = new(
                StellarSuit.Pulsar,
                "Pulsar",
                "suit-pulsar",
                "#EC4899",
                "#F9A8D4",
                "PL")
        };

    public static StellarSuitInfo Get(StellarSuit suit) =>
        SuitMap.TryGetValue(suit, out var info)
            ? info
            : SuitMap[StellarSuit.RedGiant];

    public static IReadOnlyList<StellarSuitInfo> All { get; } = SuitMap.Values.ToArray();
}
