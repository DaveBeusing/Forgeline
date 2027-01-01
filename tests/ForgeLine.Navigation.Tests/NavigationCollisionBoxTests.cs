using System.Numerics;
using Xunit;

namespace ForgeLine.Navigation.Tests;

public sealed class NavigationCollisionBoxTests
{
    [Fact]
    public void TheShortTestForUprightCellsAgreesWithTheFullOne()
    {
        var random = new Random(861);
        int met = 0;
        for (int round = 0; round < 200_000; round++)
        {
            // Lengths and turns as a sweep has them, near and far from the origin, and many that just touch.
            Vector3 origin = Spread(random, round % 2 == 0 ? 4 : 4000), half = new(1 + random.NextSingle() * 4, .5f + random.NextSingle() * 2, 1 + random.NextSingle() * 6);
            Quaternion turn = round % 3 == 0 ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle() * MathF.Tau)
                : Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(random.NextSingle() * MathF.Tau, random.NextSingle() * .6f - .3f, random.NextSingle() * .6f - .3f));
            NavigationCollisionBox body = NavigationCollisionBox.At(new NavigationPose(origin, turn), half);
            Vector3 cell = new(2, body.Bounds.Extents.Y + 1, 2);
            Vector3 center = origin + Spread(random, 9) with { Y = 0 };
            if (round % 5 == 0) center = origin + new Vector3(body.Bounds.Extents.X + cell.X, 0, random.NextSingle() * 4 - 2);

            bool expected = NavigationCollisionBox.Intersects(body, NavigationCollisionBox.AxisAligned(center, cell));
            Assert.Equal(expected, NavigationCollisionBox.IntersectsAxisAligned(body, center, cell));
            if (expected) met++;
        }

        Assert.InRange(met, 20_000, 180_000);
    }

    private static Vector3 Spread(Random random, float meters) =>
        new((random.NextSingle() * 2 - 1) * meters, (random.NextSingle() * 2 - 1) * meters, (random.NextSingle() * 2 - 1) * meters);
}
