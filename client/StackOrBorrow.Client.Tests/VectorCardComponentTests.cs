/*
 * File: VectorCardComponentTests.cs
 * Purpose: bUnit component tests verifying pure-SVG rendering, accessibility, and interactivity of Stellar Mantis vector card and HUD components.
 * Structure:
 *   - VectorCardComponentTests bUnit TestContext class testing TelemetryCardFront, SensorPingCardBack, SectorBayView, WarpVaultView, and StellarAtlasSprite
 *   - Assertions guaranteeing zero <img> tags, valid SVG symbol <use> hrefs, Sensor Ping ring/stack highlighting, and accurate re-rendering when stacks shift
 */
using Bunit;
using StackOrBorrow.Client.App.Components.Shared;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Client.Tests;

public sealed class VectorCardComponentTests : TestContext
{
    [Theory]
    [InlineData(StellarSuit.RedGiant, "#suit-redgiant", "RG")]
    [InlineData(StellarSuit.SolarFlare, "#suit-solarflare", "SF")]
    [InlineData(StellarSuit.MainSequenceStar, "#suit-mainsequencestar", "MS")]
    [InlineData(StellarSuit.EmeraldNebula, "#suit-emeraldnebula", "EN")]
    [InlineData(StellarSuit.BlueSupergiant, "#suit-bluesupergiant", "BS")]
    [InlineData(StellarSuit.Quasar, "#suit-quasar", "QS")]
    [InlineData(StellarSuit.Pulsar, "#suit-pulsar", "PL")]
    public void TelemetryCardFront_AllSevenSuits_RendersPureSvgSymbolAndZeroImgTags(
        StellarSuit suit,
        string expectedAtlasHref,
        string expectedShortCode)
    {
        var ping = new SensorPing(suit, StellarSuit.RedGiant, StellarSuit.Quasar);
        var card = new TelemetryCard($"card-{expectedShortCode.ToLowerInvariant()}-01", suit, ping);

        var cut = RenderComponent<TelemetryCardFront>(parameters => parameters
            .Add(p => p.Card, card));

        var svg = cut.Find("svg.telemetry-card-svg");
        Assert.Equal("0 0 140 200", svg.GetAttribute("viewBox"));
        Assert.Empty(cut.FindAll("img"));

        var uses = cut.FindAll("use");
        Assert.NotEmpty(uses);
        Assert.Contains(uses, u => string.Equals(u.GetAttribute("href"), expectedAtlasHref, StringComparison.Ordinal));
        Assert.Contains(expectedShortCode, cut.Markup);
    }

    [Fact]
    public void SensorPingCardBack_RendersThreeOrbitalRingsMatchingSensorPing()
    {
        var ping = new SensorPing(StellarSuit.RedGiant, StellarSuit.EmeraldNebula, StellarSuit.Pulsar);
        var clicked = false;

        var cut = RenderComponent<SensorPingCardBack>(parameters => parameters
            .Add(p => p.Ping, ping)
            .Add(p => p.DeckCount, 42)
            .Add(p => p.IsInteractive, true)
            .Add(p => p.OnClick, () => { clicked = true; }));

        Assert.Empty(cut.FindAll("img"));
        var svg = cut.Find("svg.sensor-ping-svg");
        Assert.Equal("0 0 140 200", svg.GetAttribute("viewBox"));

        var rings = cut.FindAll("circle.orbital-ring").ToList();
        Assert.Equal(3, rings.Count);
        Assert.Equal("RedGiant", rings[0].GetAttribute("data-suit"));
        Assert.Equal("EmeraldNebula", rings[1].GetAttribute("data-suit"));
        Assert.Equal("Pulsar", rings[2].GetAttribute("data-suit"));

        Assert.Contains("DECK: 42", cut.Markup);
        cut.Find("button.sensor-ping-card").Click();
        Assert.True(clicked);
    }

    [Fact]
    public void SectorBayView_RendersStaggeredStacksAndHighlightsActiveSensorPingMatches()
    {
        var ping = new SensorPing(StellarSuit.Quasar, StellarSuit.SolarFlare, StellarSuit.Pulsar);

        var quasarStack = new SectorStack(
            StellarSuit.Quasar,
            [
                new TelemetryCard("c-qs-1", StellarSuit.Quasar, ping),
                new TelemetryCard("c-qs-2", StellarSuit.Quasar, ping)
            ]);

        var blueStack = new SectorStack(
            StellarSuit.BlueSupergiant,
            [
                new TelemetryCard("c-bs-1", StellarSuit.BlueSupergiant, new SensorPing(StellarSuit.BlueSupergiant, StellarSuit.RedGiant, StellarSuit.MainSequenceStar))
            ]);

        SectorStack? clickedStack = null;

        var cut = RenderComponent<SectorBayView>(parameters => parameters
            .Add(p => p.Stacks, new[] { quasarStack, blueStack })
            .Add(p => p.ActiveSensorPing, ping)
            .Add(p => p.IsInteractive, true)
            .Add(p => p.OnStackClick, (SectorStack s) => clickedStack = s));

        Assert.Empty(cut.FindAll("img"));

        var stackNodes = cut.FindAll(".sector-stack");
        Assert.Equal(2, stackNodes.Count);

        var quasarNode = stackNodes.Single(n => n.GetAttribute("data-suit") == nameof(StellarSuit.Quasar));
        var blueNode = stackNodes.Single(n => n.GetAttribute("data-suit") == nameof(StellarSuit.BlueSupergiant));

        Assert.Contains("sector-stack-highlighted", quasarNode.ClassName);
        Assert.Equal("true", quasarNode.GetAttribute("data-matching"));
        Assert.DoesNotContain("sector-stack-highlighted", blueNode.ClassName);
        Assert.Equal("false", blueNode.GetAttribute("data-matching"));

        // Verify one representative card is rendered per suit stack (count shown in ×N badge)
        Assert.Equal(2, cut.FindAll(".sector-card-slot").Count);
        Assert.Contains("×2", quasarNode.TextContent);
        Assert.Contains("×1", blueNode.TextContent);

        quasarNode.Click();
        Assert.Equal(quasarStack, clickedStack);
    }

    [Theory]
    [InlineData(4, 10, "4 / 10", "width: 40%;")]
    [InlineData(12, 15, "12 / 15", "width: 80%;")]
    public void WarpVaultView_RendersEncryptedCountAndTargetProgress(
        int vaultCount,
        int target,
        string expectedCounter,
        string expectedProgressStyle)
    {
        var cut = RenderComponent<WarpVaultView>(parameters => parameters
            .Add(p => p.VaultCount, vaultCount)
            .Add(p => p.WinningVaultTarget, target));

        Assert.Empty(cut.FindAll("img"));
        Assert.Contains(expectedCounter, cut.Find(".warp-vault-counter").TextContent);
        Assert.Equal(expectedProgressStyle, cut.Find(".warp-vault-progress-fill").GetAttribute("style"));
        Assert.Contains("ENCRYPTED", cut.Markup);
        Assert.Contains(
            cut.FindAll("use"),
            u => string.Equals(u.GetAttribute("href"), "#icon-warp-vault", StringComparison.Ordinal));
    }

    [Fact]
    public void StellarAtlasSprite_DefinesAllSevenSuitsAndUiIconsWithoutExternalGradients()
    {
        var cut = RenderComponent<StellarAtlasSprite>();

        Assert.Empty(cut.FindAll("img"));
        Assert.DoesNotContain("url(#", cut.Markup);

        var symbolIds = cut.FindAll("symbol").Select(s => s.GetAttribute("id")).ToHashSet();
        Assert.Contains("suit-redgiant", symbolIds);
        Assert.Contains("suit-solarflare", symbolIds);
        Assert.Contains("suit-mainsequencestar", symbolIds);
        Assert.Contains("suit-emeraldnebula", symbolIds);
        Assert.Contains("suit-bluesupergiant", symbolIds);
        Assert.Contains("suit-quasar", symbolIds);
        Assert.Contains("suit-pulsar", symbolIds);
        Assert.Contains("icon-warp-vault", symbolIds);
        Assert.Contains("icon-tractor-beam", symbolIds);
    }

    [Fact]
    public void SectorBayView_ReRenderingWhenStacksShift_PreservesExactSuitSymbolsAndCounts()
    {
        var ping = new SensorPing(StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);
        var redStack = new SectorStack(StellarSuit.RedGiant, [new TelemetryCard("c-rg-1", StellarSuit.RedGiant, ping)]);
        var quasarStack = new SectorStack(
            StellarSuit.Quasar,
            [
                new TelemetryCard("c-qs-1", StellarSuit.Quasar, ping),
                new TelemetryCard("c-qs-2", StellarSuit.Quasar, ping),
                new TelemetryCard("c-qs-3", StellarSuit.Quasar, ping)
            ]);

        var cut = RenderComponent<SectorBayView>(parameters => parameters
            .Add(p => p.Stacks, new[] { redStack })
            .Add(p => p.ActiveSensorPing, ping));

        Assert.Single(cut.FindAll(".sector-stack"));
        Assert.Contains(cut.FindAll("use"), u => u.GetAttribute("href") == "#suit-redgiant");

        // Replace stacks so Quasar appears and RedGiant disappears
        cut.SetParametersAndRender(parameters => parameters
            .Add(p => p.Stacks, new[] { quasarStack })
            .Add(p => p.ActiveSensorPing, ping));

        var stackNode = Assert.Single(cut.FindAll(".sector-stack"));
        Assert.Equal(nameof(StellarSuit.Quasar), stackNode.GetAttribute("data-suit"));
        Assert.Contains("×3", stackNode.TextContent);
        Assert.Single(cut.FindAll(".sector-card-slot"));
        Assert.Contains(cut.FindAll("use"), u => u.GetAttribute("href") == "#suit-quasar");
    }
}
