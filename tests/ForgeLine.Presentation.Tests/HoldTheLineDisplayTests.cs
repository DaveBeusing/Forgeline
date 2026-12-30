using System.Numerics;
using ForgeLine.Game;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class HoldTheLineDisplayTests
{
    private static readonly HoldTheLineReadModel Start = new(HoldTheLinePhase.Preparation, 0, 10, 72, "WEST", new(100, 0, 800), new(900, 0, 800), 0, false, 0);

    [Fact]
    public void TheMinimapSaysWhatComesNext()
    {
        Assert.Equal("ATTACK 1/10 WEST IN 1:12", MatchGoalText.HoldTheLine(Start));
        Assert.Equal("ATTACK 3/10 WEST", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Attack, Attack = 3 }));
        Assert.Equal("ATTACK 4/10 EAST IN 0:05", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Pause, Attack = 3, Direction = "EAST", SecondsLeft = 5 }));
        Assert.Equal("LAST ATTACK WEST / 1:12", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Attack, Attack = 10 }));
        Assert.Equal("TOWN FALLS IN 18 S", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Attack, Attack = 3, CaptureSeconds = 12 }));
        Assert.Equal("TOWN HELD", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Over, Held = true }));
        Assert.Equal("TOWN LOST", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Over }));
    }

    [Fact]
    public void TheMinimapMarksTheTownAndTheAnnouncedDirection()
    {
        var symbols = new List<RtsMinimapSymbol>();
        RtsMinimapModelBuilder.AddTown(symbols, Start);
        Assert.Equal([(RtsMinimapSymbolKind.Objective, Start.Town), (RtsMinimapSymbolKind.AttackNotification, Start.Arrival)], symbols.Select(symbol => (symbol.Kind, symbol.WorldPosition)));
        symbols.Clear();
        RtsMinimapModelBuilder.AddTown(symbols, Start with { Phase = HoldTheLinePhase.Over });
        Assert.Single(symbols);
        // Before the first direction is known only the town is marked.
        symbols.Clear();
        RtsMinimapModelBuilder.AddTown(symbols, Start with { Direction = "" });
        Assert.Single(symbols);
    }
}
