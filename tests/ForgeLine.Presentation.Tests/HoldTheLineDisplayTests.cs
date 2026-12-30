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
        Assert.Equal("Attack 1/10 from the west in 1:12", MatchGoalText.HoldTheLine(Start));
        Assert.Equal("Attack 3/10 from the west", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Attack, Attack = 3 }));
        Assert.Equal("Attack 4/10 from the east in 0:05", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Pause, Attack = 3, Direction = "EAST", SecondsLeft = 5 }));
        Assert.Equal("Last attack from the west, 1:12", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Attack, Attack = 10 }));
        Assert.Equal("Town falls in 18 s", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Attack, Attack = 3, CaptureSeconds = 12 }));
        Assert.Equal("Town held", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Over, Held = true }));
        Assert.Equal("Town lost", MatchGoalText.HoldTheLine(Start with { Phase = HoldTheLinePhase.Over }));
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
