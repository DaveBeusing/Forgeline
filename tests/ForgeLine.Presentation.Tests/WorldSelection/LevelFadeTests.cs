using System.Numerics;
using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Presentation.Tests.WorldSelection;

/// <summary>Detail levels must not jump, and both ways to choose objects have to show the same change.</summary>
[Collection("Native scene output")]
public sealed class LevelFadeTests
{
    private const int Opacity = 19;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothWaysBlendTheSameObjectsWhileTheCameraZooms(bool assets)
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer(assets ? CardSelectionTests.Assets.Value : null),
            reference = stage.CreateReference(assets ? CardSelectionTests.Assets.Value : null);
        double moment = 4_194_200; // The clock of the graphics card starts again on the way.
        card.BlendsLevels = reference.BlendsLevels = true;
        card.FadeClock = reference.FadeClock = () => moment;
        var battle = new SelectionBattle(2400);
        var camera = new RtsCamera(new() { MaximumDistance = 8000 });
        var materials = new Dictionary<int, int>();
        int blended = 0;
        for (int picture = 0; picture < 60; picture++)
        {
            moment += 16;
            // Down for a while, then back up. Changes that have not finished turn around.
            float distance = 700 * MathF.Pow(.95f, picture < 40 ? picture : 80 - picture);
            camera.ApplyState(camera.CaptureState() with { Target = new(picture, 0, 20), Distance = distance });
            var request = new ViewRequest(camera, battle.World, .4f, 1);
            List<DrawnRow>[] expected = stage.DrawReference(reference, request), actual = stage.Draw(card, request);
            Assert.True(card.CardSelects);
            blended += Round(expected[^2]);
            Round(actual[^2]);
            for (int view = 0; view < expected.Length - 1; view++)
            {
                (int missing, int extra) = CardSelectionTests.Compare(expected[view], actual[view], materials, out string detail);
                Assert.True(missing + extra <= 4, $"picture {picture} view {view}: {missing} missing, {extra} extra of {expected[view].Count}. {detail}");
                Assert.DoesNotContain(view == expected.Length - 2 ? [] : actual[view], static row => row.Words[Opacity] is < 0 or > 1);
            }
        }
        Assert.True(blended > 200, $"Only {blended} parts were blended.");

        // Without another change, everything is whole again.
        moment += LevelFade.Milliseconds;
        var last = new ViewRequest(camera, battle.World, .4f, 1);
        Assert.Equal(0, Round(stage.DrawReference(reference, last)[^2]));
        Assert.Equal(0, Round(stage.Draw(card, last)[^2]));

        static int Round(List<DrawnRow> rows)
        {
            int count = 0;
            foreach (DrawnRow row in rows)
            {
                if (row.Words[Opacity] is >= 0 and <= 1) continue;
                row.Words[Opacity] = MathF.Round(row.Words[Opacity], 3);
                count++;
            }
            return count;
        }
    }

    [Fact]
    public void UnitsFadeIntoTheirSymbolsAndKeepTheirSize()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = stage.CreateRenderer(), reference = stage.CreateReference();
        var battle = new SelectionBattle(2400);
        RtsCameraSettings settings = new() { MaximumDistance = 8000, Overview = new() };
        var materials = new Dictionary<int, int>();
        float? height = null;
        foreach ((float distance, float share) in new[] { (1200f, 1f), (1550f, .5f), (1700f, .2f), (1900f, 0f) })
        {
            var camera = new RtsCamera(settings);
            camera.ApplyState(camera.CaptureState() with { Target = default, Distance = distance });
            Assert.Equal(share, RtsOverviewDetail.UnitShare(camera), 3);
            var request = new ViewRequest(camera, battle.World, 0, null);
            List<DrawnRow> expected = stage.DrawReference(reference, request)[^2], actual = stage.Draw(card, request)[^2];
            Assert.Equal((0, 0), CardSelectionTests.Compare(expected, actual, materials, out _));
            DrawnRow[] units = [.. actual.Where(row => row.Words[Opacity] > 1)];
            Assert.Equal(share is > 0 and < 1, units.Length > 0);
            Assert.All(units, row => Assert.Equal(LevelFade.Coming(share), row.Words[Opacity], 3));
            if (units.Length == 0) continue;
            height ??= units.Max(static row => row.Words[5]);
            Assert.Equal(height.Value, units.Max(static row => row.Words[5]), 3);
        }
    }

    [Fact]
    public void TheTwoLevelsAlwaysShareAllPixels()
    {
        // The rule of LevelFade.hlsli for every threshold of the pattern.
        for (float share = 0; share <= 1; share += .01f)
            for (int step = 0; step < 16; step++)
            {
                float threshold = (step + .5f) / 16;
                bool comes = LevelFade.Coming(share) - 2 - threshold >= 0, goes = threshold + LevelFade.Going(share) >= 0;
                Assert.True(comes || goes);
                Assert.True(!(comes && goes) || MathF.Abs(threshold - share) < 1e-6f);
            }
    }
}
