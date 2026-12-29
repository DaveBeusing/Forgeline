using System.Numerics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class RiverMapTests
{
    [Fact]
    public void Survey()
    {
        // Not a check: FORGELINE_RIVER_SURVEY=side,rivers,first,count,profile prints how many seeds give a valid map.
        if (Environment.GetEnvironmentVariable("FORGELINE_RIVER_SURVEY") is not { Length: > 0 } text) return;
        string[] parts = text.Split(',');
        int side = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), rivers = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), first = int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture), count = int.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture);
        int valid = 0;
        var lines = new string[count];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var recipe = new GeneratedMapRecipe().WithSize(side, side).WithRivers(rivers).Terrain;
            recipe = recipe with { Generation = recipe.Generation with { Seed = (ulong)(first + i) } };
            var result = ProceduralStrategicLayoutGenerator.Generate(ProceduralTerrainFactory.Create(recipe).Terrain, recipe.Generation);
            if (result.Layout is not null) Interlocked.Increment(ref valid);
            lines[i] = $"{first + i} {(result.Layout is null ? "FAIL" : "ok " + result.Layout.Attempts)} {watch.ElapsedMilliseconds} ms " + string.Join(" | ", result.Attempts.Select(a => a.Code + ": " + a.Message.ReplaceLineEndings(" ")[..Math.Min(900, a.Message.Length)]));
        });
        File.WriteAllLines($"/tmp/survey-{side}-{rivers}.txt", [$"{valid} of {count}", .. lines]);
    }
}
