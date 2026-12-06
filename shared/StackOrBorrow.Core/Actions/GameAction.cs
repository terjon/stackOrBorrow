/*
 * File: GameAction.cs
 * Purpose: Defines the polymorphic player maneuver action contracts for Stellar Mantis gameplay.
 * Structure:
 *   - GameAction: Polymorphic JSON base record keyed by "$actionType"
 *   - HarvestAction: Draw-to-own-bay maneuver attempting to vault matching suit stacks
 *   - SpacePiracyAction: Rival-targeting maneuver with optional CalledSuit for Hardcore Telemetry mode
 */
using System.Text.Json.Serialization;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Actions;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$actionType")]
[JsonDerivedType(typeof(HarvestAction), "harvest")]
[JsonDerivedType(typeof(SpacePiracyAction), "spacePiracy")]
public abstract record GameAction(string PlayerId);

/// <summary>
/// Maneuver A: Flip the top card of the Deep Space Deck into your own Sector Bay.
/// If it matches an existing stack in your Sector Bay, transfer the drawn card and all matching
/// cards face-down into your Warp Vault. Otherwise leave it face-up in your Sector Bay.
/// </summary>
public sealed record HarvestAction(string PlayerId) : GameAction(PlayerId);

/// <summary>
/// Maneuver B: Target a rival commander and flip the top card into their Sector Bay.
/// If it matches a suit in their Sector Bay (and matches CalledSuit when HardcoreTelemetry is enabled),
/// tractor-beam the drawn card and all matching cards into your own Sector Bay.
/// Otherwise leave the revealed card in the rival's Sector Bay as salvage.
/// </summary>
public sealed record SpacePiracyAction(
    string PlayerId,
    string TargetPlayerId,
    StellarSuit? CalledSuit = null) : GameAction(PlayerId);
