using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Graphics;
using ForgeLine.Presentation.WorldSelection;
using Xunit;

namespace ForgeLine.Presentation.Tests.WorldSelection;

/// <summary>The graphics card has to choose the same objects, detail levels and shadows as the processor.</summary>
[Collection("Native scene output")]
public sealed class CardSelectionTests
{
    private const int RowWords = 28, MaterialWord = 20;
    internal static readonly Lazy<RuntimeAssetCatalog> Assets = new(() => RuntimeAssetCatalog.Load(Path.Combine(RepositoryRoot(), "assets/runtime")));

    [Theory]
    [InlineData(false, 700)]
    [InlineData(true, 300)]
    public void AThousandRandomViewsShowTheObjectsOfTheReference(bool assets, int pictures)
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer(assets ? Assets.Value : null), reference = stage.CreateReference(assets ? Assets.Value : null);
        var battle = new SelectionBattle(2400);
        var random = new Random(assets ? 7 : 8);
        var camera = new RtsCamera(new() { MaximumDistance = 8000 });
        var materials = new Dictionary<int, int>();
        long rows = 0, wrong = 0, chosen = 0;
        for (int picture = 0; picture < pictures; picture++)
        {
            if (picture % 3 == 0) battle.Tick();
            // Every other picture only moves a little, so that the last detail level matters.
            RtsCameraState state = camera.CaptureState();
            camera.ApplyState(picture % 2 == 1 ? state with { Distance = state.Distance * (.9f + random.NextSingle() * .2f) } : state with
            {
                Target = new(Next(-700, 700), 0, Next(-700, 700)), YawRadians = Next(-3, 3), Distance = 25 * MathF.Pow(2, Next(0, 7.5f))
            });
            var highlights = new UnitHighlightView(SelectionBattle.Player, Hovered: battle.Instances[random.Next(200)].Entity,
                Selected: [.. battle.Instances.Skip(picture % 100).Take(picture % 5 * 20).Select(static item => item.Entity)]);
            var settings = new TacticalDisplaySettings { UnitHighlights = (UnitHighlightMode)(picture % 3) };
            card.ConfigureHighlights(highlights, settings, 1); reference.ConfigureHighlights(highlights, settings, 1);
            var request = new ViewRequest(camera, battle.World, random.NextSingle(), picture * .13);
            List<DrawnRow>[] expected = stage.DrawReference(reference, request), actual = stage.Draw(card, request);
            Assert.True(card.CardSelects);
            // The motion has a test of its own.
            for (int view = 0; view < expected.Length - 1; view++)
            {
                (int missing, int extra) = Compare(expected[view], actual[view], materials, out string detail);
                Assert.True(missing + extra <= 4, $"picture {picture} view {view}: {missing} missing, {extra} extra of {expected[view].Count}. {detail}");
                rows += expected[view].Count; wrong += missing + extra;
            }
            chosen += card.Selector!.Counts.Visible;
        }
        Assert.True(rows > pictures * 200L);
        Assert.True(chosen > pictures * 20L);
        // An object that touches the edge of a view or of a detail level may round to the other side on another adapter.
        Assert.True(wrong * 50_000 <= rows, $"{wrong} of {rows} rows differ.");

        float Next(float from, float to) => from + random.NextSingle() * (to - from);
    }

    [Fact]
    public void OnlyDrawCallsThatShowSomethingCount()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer(Assets.Value), reference = stage.CreateReference(Assets.Value);
        var battle = new SelectionBattle(3000);
        battle.Tick();
        var highlights = new UnitHighlightView(SelectionBattle.Player, Selected: [.. battle.Instances.Take(40).Select(static item => item.Entity)]);
        var settings = new TacticalDisplaySettings { UnitHighlights = UnitHighlightMode.All };
        card.ConfigureHighlights(highlights, settings, 1); reference.ConfigureHighlights(highlights, settings, 1);
        var camera = new RtsCamera(new() { InitialDistance = 300 });
        var request = new ViewRequest(camera, battle.World, .5f, 1);
        // The counts of a frame arrive when its number comes back.
        for (int i = 0; i < 4; i++) { stage.DrawReference(reference, request); stage.Draw(card, request); }
        InstanceRenderDiagnostics expected = reference.LastDiagnostics, actual = card.LastDiagnostics;
        Assert.True(card.CardSelects);
        Assert.True(expected.DrawCalls > 0 && expected.HighlightDrawCalls > 0);
        // The graphics card can put meshes with different materials into one call.
        Assert.InRange(actual.DrawCalls, 1, expected.DrawCalls);
        Assert.Equal(expected.HighlightDrawCalls, actual.HighlightDrawCalls);
        Assert.Equal(0, expected.EmptyDrawCalls);
        Assert.True(actual.EmptyDrawCalls > 0);
    }

    [Fact]
    public void AFullListLowersTheDetailButKeepsEveryObject()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer(Assets.Value), roomy = stage.CreateRenderer(Assets.Value);
        card.UsualCardRows = 1;
        var battle = new SelectionBattle(3000, half: 150);
        battle.Tick();
        var camera = new RtsCamera(new() { InitialDistance = 260 });
        var request = new ViewRequest(camera, battle.World, .5f, 1);
        stage.Draw(roomy, request); stage.Draw(card, request);
        // The counts of a frame arrive when its number comes back.
        for (int i = 0; i < 3; i++) { stage.Draw(roomy, request); stage.Draw(card, request); }
        Assert.False(roomy.LastDiagnostics.DetailReduced);
        Assert.True(card.LastDiagnostics.DetailReduced);
        List<DrawnRow> all = stage.Draw(roomy, request)[^2], low = stage.Draw(card, request)[^2];
        Assert.Equal(Places(all), Places(low));
        Assert.True(roomy.Selector!.Counts.Level0 > 100);
        Assert.Equal(roomy.Selector.Counts.Visible, card.Selector!.Counts.Visible);
        Assert.True(low.Sum(static row => (long)row.IndexCount) < all.Sum(static row => (long)row.IndexCount));

        static HashSet<(float, float)> Places(List<DrawnRow> rows) => [.. rows.Select(static row => (MathF.Round(row.Words[12], 1), MathF.Round(row.Words[14], 1)))];
    }

    [Theory]
    [InlineData(1_000_000)]
    [InlineData(900)]
    [InlineData(150)]
    [InlineData(0)]
    public void ShadowsKeepTheirLimitAndLeaveOutTheSmallestObjects(int casters)
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer(), reference = stage.CreateReference();
        var battle = new SelectionBattle(3000, half: 250);
        // Only what the graphics card draws, so that the limit is its own.
        battle.Instances.RemoveAll(static item => item.UnitFeature.IsSpecified || item.BuildingFeature.IsSpecified);
        battle.Tick();
        var request = new ViewRequest(new(new() { InitialDistance = 200 }), battle.World, .5f, 1);
        List<DrawnRow>[] expected = stage.DrawReference(reference, request), actual = stage.Draw(card, request with { Casters = casters });
        for (int view = 0; view < expected.Length - 2; view++)
        {
            Assert.InRange(actual[view].Count, casters >= expected[view].Count ? expected[view].Count : casters * 3 / 4, casters);
            (_, int extra) = Compare(expected[view], actual[view], [], out _);
            Assert.Equal(0, extra);
        }
        // The camera sees the same as ever.
        Assert.Equal((0, 0), Compare(expected[^2], actual[^2], [], out _));
    }

    [Fact]
    public void MarkedObjectsOfOneColorFollowEachOther()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer();
        var battle = new SelectionBattle(3000, half: 120);
        card.ConfigureHighlights(new(SelectionBattle.Player, Hovered: battle.Instances[13].Entity,
            Selected: [.. battle.Instances.Take(300).Select(static item => item.Entity)]), new TacticalDisplaySettings(), 1);
        // Without assets every part is the same cube, so the silhouettes are one draw call and the outlines another.
        List<DrawnRow> marks = stage.Draw(card, new(new(new() { InitialDistance = 900, MaximumDistance = 2000 }), battle.World, .5f, 1))[^2]
            .FindAll(static row => row.Words[MaterialWord + 2] > 0);
        List<(float, float, float)> kinds = [.. marks.Select(static row => (row.Words[16], row.Words[17], row.Words[MaterialWord + 2]))];
        int runs = 1 + Enumerable.Range(1, kinds.Count - 1).Count(index => kinds[index] != kinds[index - 1]);
        Assert.True(kinds.Distinct().Count() >= 5);
        Assert.Equal(kinds.Distinct().Count(), runs);
    }

    [Fact]
    public void WhatTheSideNoLongerSeesLeavesTheGraphicsMemory()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer();
        var battle = new SelectionBattle(1200);
        battle.Tick();
        var request = new ViewRequest(new(new() { InitialDistance = 900 }), battle.World, 1, 1);
        stage.Draw(card, request);
        Assert.True(Shown() > 800);
        battle.Instances.RemoveRange(0, 700);
        battle.Tick();
        stage.Draw(card, request);
        Assert.Equal(Enumerable.Range(0, battle.World.InstanceCount).Count(index => card.CardObjects!.KindOf(card.Tables.SlotOf(index)) >= ObjectKind.Card), Shown());

        // Another match starts with nothing.
        var next = new SelectionBattle(300, session: 2);
        battle.Continue(next);
        List<DrawnRow>[] drawn = stage.Draw(card, request);
        Assert.True(card.CardSelects);
        Assert.True(Shown() is > 0 and <= 300);
        using SimpleInstanceRenderer reference = stage.CreateReference();
        Assert.Equal((0, 0), Compare(stage.DrawReference(reference, request)[^2], drawn[^2], [], out _));

        int Shown()
        {
            SelectionRecord[] records = stage.Read<SelectionRecord>(card.CardObjects!.Records.Buffer!, card.CardObjects.Records.Capacity);
            Assert.True(records.AsSpan().SequenceEqual(card.CardObjects.Records.Items));
            return records.Count(static record => record.Look != 0);
        }
    }

    [Fact]
    public void MotionFollowsTheSameObjects()
    {
        using var stage = new SelectionStage(DirectionalShadowQuality.Low);
        using SimpleInstanceRenderer card = stage.CreateRenderer(Assets.Value), reference = stage.CreateReference(Assets.Value);
        var battle = new SelectionBattle(1500, half: 200);
        var camera = new RtsCamera(new() { InitialDistance = 200 });
        int moved = 0, missed = 0, added = 0;
        for (int picture = 0; picture < 40; picture++)
        {
            if (picture % 3 == 0) battle.Tick();
            var request = new ViewRequest(camera, battle.World, picture % 3 / 3f + .1f, picture * .02);
            List<DrawnRow> expected = stage.DrawReference(reference, request)[^1], actual = stage.Draw(card, request)[^1];
            // Tiny turns are lost in the rounding of either side.
            List<DrawnRow> clear = expected.FindAll(Moves);
            (int missing, _) = Compare(clear, actual, [], out _);
            (int unknown, _) = Compare(actual.FindAll(Moves), expected, [], out _);
            moved += clear.Count; missed += missing; added += unknown;
        }
        // An object that the processor hands over has no past for one picture, as after any change of its detail.
        Assert.True(moved > 3000);
        Assert.True(missed * 50 < moved, $"{missed} of {moved} moving parts are missing.");
        // The graphics card still knows the way of an object that has just been damaged and shows another mesh now.
        Assert.True(added * 200 < moved, $"{added} parts move that should not, beside {moved}.");

        static bool Moves(DrawnRow row) => Enumerable.Range(0, 16).Any(word => MathF.Abs(row.Words[word] - row.Words[word + 16]) > 1e-3f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDiagnosticsCountTheSameParts(bool assets)
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer(assets ? Assets.Value : null), reference = stage.CreateReference(assets ? Assets.Value : null);
        var battle = new SelectionBattle(1500, half: 200);
        battle.Tick();
        var request = new ViewRequest(new(new() { InitialDistance = 400 }), battle.World, .5f, 1);
        stage.DrawReference(reference, request);
        // The counts of a frame arrive when its number comes back.
        for (int i = 0; i < 4; i++) stage.Draw(card, request);
        Assert.True(card.LastDiagnostics.ChosenByGraphicsCard > 0);
        Assert.Equal(Parts(reference.LastDiagnostics), Parts(card.LastDiagnostics));
        Assert.Equal(assets, card.LastDiagnostics.TexturedRuntimeMeshInstances > 0);

        static (int, int, int, int) Parts(InstanceRenderDiagnostics counts) =>
            (counts.VisibleInstances, counts.RuntimeMeshInstances, counts.TexturedRuntimeMeshInstances, counts.FallbackMeshInstances);
    }

    [Fact]
    public void ACaptureComesFromTheProcessor()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer(), reference = stage.CreateReference();
        card.SelectsOnCard = null; card.WritesFromTables = null;
        var battle = new SelectionBattle(2000);
        battle.Tick();
        var request = new ViewRequest(new(new() { InitialDistance = 500 }), battle.World, .5f, 1);
        stage.Draw(card, request);
        Assert.True(card.CardSelects);
        List<DrawnRow>[] expected = stage.DrawReference(reference, request), captured = stage.Draw(card, request with { Captured = true });
        Assert.False(card.CardSelects);
        for (int view = 0; view < expected.Length - 1; view++) Assert.Equal((0, 0), Compare(expected[view], captured[view], [], out _));
        stage.Draw(card, request);
        Assert.True(card.CardSelects);
    }

    /// <summary>
    /// Finds a partner for every row. Colors, materials and meshes are the same, places may differ by rounding. Each
    /// device has given its own numbers to the materials, so <paramref name="materials"/> notes which ones belong together.
    /// </summary>
    internal static (int Missing, int Extra) Compare(List<DrawnRow> expected, List<DrawnRow> actual, Dictionary<int, int> materials, out string detail)
    {
        var open = new Dictionary<(int, int, int), List<DrawnRow>>();
        foreach (DrawnRow row in actual)
        {
            var cell = Cell(row);
            if (!open.TryGetValue(cell, out List<DrawnRow>? rows)) open.Add(cell, rows = []);
            rows.Add(row);
        }
        int missing = 0;
        detail = "";
        foreach (DrawnRow row in expected)
        {
            if (Take(row)) continue;
            if (missing++ == 0) detail = "missing " + Describe(row);
        }
        int extra = actual.Count - (expected.Count - missing);
        if (extra > 0) detail += " extra " + Describe(open.Values.First(static rows => rows.Count > 0)[0]);
        return (missing, extra);

        bool Take(DrawnRow row)
        {
            (int x, int z, _) = Cell(row);
            for (int near = 0; near < 9; near++)
            {
                if (!open.TryGetValue((x + near % 3 - 1, z + near / 3 - 1, row.IndexCount), out List<DrawnRow>? rows)) continue;
                int index = rows.FindIndex(other => Same(row, other, materials));
                if (index < 0) continue;
                rows.RemoveAt(index);
                return true;
            }
            return false;
        }

        static (int, int, int) Cell(DrawnRow row) => ((int)MathF.Floor(row.Words[12]), (int)MathF.Floor(row.Words[14]), row.IndexCount);
        static string Describe(DrawnRow row) => $"[{row.IndexCount} {row.FirstIndex}: {string.Join(' ', row.Words)}]";
    }

    private static bool Same(DrawnRow left, DrawnRow right, Dictionary<int, int> materials)
    {
        if (left.FirstIndex != right.FirstIndex) return false;
        bool instance = left.Words.Length == RowWords;
        for (int word = 0; word < left.Words.Length; word++)
            if (instance && word == MaterialWord) continue;
            else if (word < 16 || !instance
                ? !(MathF.Abs(left.Words[word] - right.Words[word]) <= (word % 16 >= 12 ? 2e-3f : 3e-4f))
                : BitConverter.SingleToUInt32Bits(left.Words[word]) != BitConverter.SingleToUInt32Bits(right.Words[word])) return false;
        if (!instance) return true;
        int material = BitConverter.SingleToInt32Bits(right.Words[MaterialWord]), own = BitConverter.SingleToInt32Bits(left.Words[MaterialWord]);
        return materials.TryAdd(own, material) || materials[own] == material;
    }

    private static string RepositoryRoot()
    {
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path is not null; path = path.Parent)
            if (File.Exists(Path.Combine(path.FullName, "ForgeLine.sln"))) return path.FullName;
        throw new DirectoryNotFoundException("ForgeLine.sln was not found.");
    }
}
