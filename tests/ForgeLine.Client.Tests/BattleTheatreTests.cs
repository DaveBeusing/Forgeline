using System.Diagnostics;
using System.Numerics;
using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class BattleTheatreTests
{
    [Fact]
    public void Probe()
    {
        var w = Stopwatch.StartNew();
        using BattleTheatre theatre = BattleTheatreMap.Create(null, token: TestContext.Current.CancellationToken);
        Console.WriteLine($"PROBE created {w.Elapsed.TotalSeconds:0.0}s fronts {string.Join(' ', theatre.Fronts)}"); w.Restart();
        VisualReferenceScene scene = theatre.Freeze();
        Console.WriteLine($"PROBE frozen {w.Elapsed.TotalSeconds:0.0}s"); w.Restart();
        RenderInstance[] all = scene.Snapshot.Instances.ToArray();
        Console.WriteLine($"PROBE all={all.Length} tick={scene.Snapshot.Tick.Value} units={all.Count(x => x.UnitFeature.IsSpecified && !x.UnitFeature.IsWreck)} fx={all.Count(x => x.VfxFeature.IsSpecified)} b={all.Count(x => x.BuildingFeature.IsSpecified)} c={all.Count(x => x.ConveyorFeature.IsSpecified)} fp {scene.Fingerprint[..8]}");
        int before = theatre.CountUnits();
        theatre.StartFighting();
        var t = new List<double>(); var e = new List<double>();
        for (int i = 0; i < 30; i++) { t.Add(theatre.Advance().TotalMilliseconds); Console.WriteLine($"PROBE t{i} {t[^1]:0}"); e.Add(theatre.LastExtraction.TotalMilliseconds); }
        t.Sort(); e.Sort();
        Console.WriteLine($"PROBE tick {t[15]:0.0}/{t[25]:0.0}/{t[29]:0.0} extract {e[15]:0.0}/{e[25]:0.0}/{e[29]:0.0} units {before}->{theatre.CountUnits()}");
    }
}
