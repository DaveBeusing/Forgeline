using System.Diagnostics;
using System.Globalization;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.MapCompiler;

/// <summary>Counts how many seeds of one size give a valid map, and says why the others do not.</summary>
internal static class GeneratedMapSurveyCommand
{
    internal static int Run(string[] args)
    {
        int side = Read("--side", 8), rivers = Read("--rivers", 0), first = Read("--first", 1), count = Read("--count", 20);
        if (args.Length % 2 != 1 || count is < 1 or > 1000 || first < 0)
            throw new ArgumentException("Use --survey-generated-maps [--side chunks] [--rivers 0|1|2] [--corner-starts 0|1] [--coast 0|1] [--fields 0|1] [--hill-height mm] [--ridge-height mm] [--first seed] [--count 1..1000].");
        GeneratedMapRecipe recipe = new GeneratedMapRecipe().WithSize(side, side).WithRivers(rivers).WithCornerStarts(Read("--corner-starts", 0) != 0);
        recipe = recipe with { Terrain = recipe.Terrain with { HillHeightMillimeters = Read("--hill-height", 18_000), RidgeHeightMillimeters = Read("--ridge-height", 24_000) } };
        if (Read("--fields", 1) != 0) recipe = recipe.WithFields();
        if (Read("--coast", 0) != 0) recipe = recipe.WithCoast();
        recipe.Validate();
        var lines = new string[count];
        int valid = 0;
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 4) }, i =>
        {
            long started = Stopwatch.GetTimestamp();
            var terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { Seed = (ulong)(first + i) } };
            ProceduralStrategicLayoutResult result = ProceduralStrategicLayoutGenerator.Generate(ProceduralTerrainFactory.Create(terrain).Terrain, terrain.Generation);
            if (result.Layout is not null) Interlocked.Increment(ref valid);
            lines[i] = string.Create(CultureInfo.InvariantCulture, $"seed {first + i}: {(result.Layout is null ? "rejected" : "valid")}, {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms") +
                string.Concat(result.Attempts.Select(attempt => $" | {attempt.Code}: {attempt.Message.ReplaceLineEndings(" ")}"));
        });
        foreach (string line in lines) Console.WriteLine(line);
        Console.WriteLine(FormattableString.Invariant($"{valid} of {count} seeds give a valid map of {side} chunks with {rivers} river(s)."));
        return 0;

        int Read(string name, int otherwise)
        {
            int at = Array.IndexOf(args, name);
            return at < 0 ? otherwise : at + 1 < args.Length && int.TryParse(args[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value
                : throw new ArgumentException($"{name} needs a number.");
        }
    }
}
