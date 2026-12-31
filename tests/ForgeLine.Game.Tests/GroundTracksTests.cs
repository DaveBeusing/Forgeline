using System.Numerics;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class GroundTracksTests
{
    private static readonly UnitId Tank = UnitIds.MainBattleTank;

    [Fact]
    public void PiecesKeepTheirPlaceAcrossTheBorderOfAChunk()
    {
        var field = new GroundTrackField();
        field.Add(new(-1, 254), new(-6.5f, 258.25f), 1.3f, Tank);
        GroundTrackChunk chunk = Assert.Single(field.Capture());
        Assert.Equal((-1, 0), (chunk.X, chunk.Z));
        GroundTrack track = Assert.Single(chunk.Tracks.ToArray());
        Assert.Equal((new Vector2(255, 254), new Vector2(-5.5f, 4.25f), Tank), (track.From, track.Along, track.UnitId));
        Assert.Equal(1.3f, track.ApartMeters, .02f);
        Assert.Equal(12, System.Runtime.CompilerServices.Unsafe.SizeOf<GroundTrack>());
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Add(Vector2.Zero, new(500, 0), 1, Tank));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Add(Vector2.Zero, new(float.NaN, 0), 1, Tank));
    }

    [Fact]
    public void AColumnWearsOneTrackDownAndSharesUnchangedChunks()
    {
        var field = new GroundTrackField();
        Drive(0);
        int single = field.Count;
        float fresh = field.Capture()[0].Tracks[0].Strength;
        for (int i = 1; i < 60; i++) Drive(i * .1f % 4, back: i % 2 == 1);
        // Sixty vehicles leave no more than pieces a quarter of their length apart.
        Assert.InRange(field.Count, single, single * 4);
        Assert.Contains(field.Capture()[0].Tracks.ToArray(), track => track.Strength > fresh + .2f);
        IReadOnlyList<GroundTrackChunk> before = field.Capture();
        Assert.Same(before, field.Capture());
        field.Add(new(700, 700), new(704, 700), 1.2f, Tank);
        Assert.Same(before[0], field.Capture()[0]);
        // Another way across it is a new track.
        int count = field.Count;
        field.Add(new(50, 6), new(50, 14), 1.2f, Tank);
        Assert.Equal(count + 1, field.Count);

        void Drive(float start, bool back = false)
        {
            for (int step = 0; step < 24; step++)
            {
                Vector2 from = new(10 + start + step * 4, 10), to = from + new Vector2(4, 0);
                if (back) field.Add(to, from, 1.2f, Tank); else field.Add(from, to, 1.2f, Tank);
            }
        }
    }

    [Fact]
    public void AFullChunkLosesItsOldestPiecesAfterTheyHaveFaded()
    {
        var field = new GroundTrackField();
        for (int i = 0; i < 2_000; i++) field.Add(new(i % 50 * 5, i / 50 * 6), new(i % 50 * 5 + 1, i / 50 * 6 + 4), 1, Tank);
        GroundTrackChunk chunk = Assert.Single(field.Capture());
        Assert.Equal(GroundTrackField.MaximumPerChunk, chunk.Tracks.Length);
        Assert.Equal(GroundTrackField.MaximumPerChunk, field.Count);
        Assert.InRange(chunk.Fade(0), 0, .01f);
        Assert.Equal(1, chunk.Fade(GroundTrackField.FadingPerChunk));
        Assert.Equal(1, new GroundTrackChunk(0, 0, [chunk.Tracks[0]]).Fade(0));
    }
}
