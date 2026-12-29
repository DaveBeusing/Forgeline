using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.Presentation.Squads;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>Where the soldiers of a squad go, seen from above.</summary>
public sealed class SquadFormationTests
{
    private const double Tick = .05;
    private static readonly InfantryActionInput Live = new(true, false, false, false, false, 0, false, InfantryPosture.Standing);

    [Fact]
    public void InTheOpenASquadSpreadsOutAndNobodyIsTooFarAway()
    {
        var squad = new Squad(new(null, [], []));
        squad.Wait(40);
        for (int i = 0; i < 4; i++)
        {
            Assert.InRange(squad.Place(i).Length(), 0, SquadSoldiers.MostDistance);
            for (int k = 0; k < i; k++) Assert.True(Vector2.Distance(squad.Place(i), squad.Place(k)) > 1.4f);
        }
        // They watch different sides.
        Assert.True(squad.Soldiers.All.ToArray().Max(static soldier => MathF.Abs(soldier.Turn)) > 1.5f);
        squad.March(new(0, 4), 100);
        Assert.True(Enumerable.Range(1, 3).All(i => squad.Place(i).Y < squad.Place(0).Y), "The leader is ahead.");
    }

    [Fact]
    public void OnARoadASquadMarchesInAColumn()
    {
        var road = new SquadSurroundings(null, [], [(new Vector2(0, -50), new Vector2(0, 200), 5)]);
        var squad = new Squad(road); squad.March(new(0, 4), 120);
        for (int i = 0; i < 4; i++) Assert.InRange(MathF.Abs(squad.Place(i).X), .3f, 1.3f);
        float[] ahead = [.. Enumerable.Range(0, 4).Select(i => squad.Place(i).Y).Order()];
        for (int i = 1; i < 4; i++) Assert.True(ahead[i] - ahead[i - 1] > 1.2f);
        // Across the road there is nothing to follow.
        var crossing = new Squad(road); crossing.March(new(4, 0), 10);
        Assert.True(Enumerable.Range(0, 4).Max(i => squad.Place(i).Y) > Enumerable.Range(0, 4).Max(i => crossing.Place(i).Y));
    }

    [Theory]
    [InlineData(0, 2, true)]
    [InlineData(1, -2, true)]
    [InlineData(7.6f, .5f, false)]
    public void BehindAWallASquadLinesUpAlongIt(float x, float z, bool alongX)
    {
        // A wall of 12 m by 1 m around the origin.
        var wall = new SquadSurroundings(null, [GroundBox.Of(new AxisAlignedBounds(new(-6, 0, -.5f), new(6, 3, .5f)))], []);
        var squad = new Squad(wall, new(x, z)); squad.Wait(200);
        Vector2[] places = [.. Enumerable.Range(0, 4).Select(i => squad.Place(i) + new Vector2(x, z))];
        if (alongX)
        {
            Assert.All(places, place => Assert.Equal(MathF.Sign(z) * (.5f + SquadSurroundings.BodyRadius + .15f), place.Y, .15f));
            float[] along = [.. places.Select(static place => place.X).Order()];
            for (int i = 1; i < 4; i++) Assert.InRange(along[i] - along[i - 1], 1.4f, 2);
        }
        Assert.All(places, place => Assert.False(wall.IsInside(place)));
        Assert.All(places, place => Assert.InRange(Vector2.Distance(place, new(x, z)), 0, SquadSoldiers.MostDistance + .01f));
    }

    [Fact]
    public void InATrenchASquadSpreadsAlongTheTrench()
    {
        var entities = new EntityRegistry();
        EntityId trench = entities.CreateEntity();
        entities.AddComponent(trench, new WorldTransform(default, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), new(8, 1, 2)));
        entities.AddComponent(trench, new CompletedBuilding(BuildingIds.Trench, new(1), SimulationTick.Zero));
        entities.AddComponent(trench, new Fortification(FortificationKind.Trench));
        var ground = new SquadSurroundings(null, [], []); ground.Update(entities, []);
        var squad = new Squad(ground, new(.8f, 1)); squad.Wait(200);
        Vector2[] places = [.. Enumerable.Range(0, 4).Select(i => squad.Place(i) + new Vector2(.8f, 1))];
        Assert.All(places, static place => { Assert.InRange(place.X, -.5f, .5f); Assert.InRange(place.Y, -4, 4); });
        float[] along = [.. places.Select(static place => place.Y).Order()];
        for (int i = 1; i < 4; i++) Assert.InRange(along[i] - along[i - 1], 1.4f, 2);
    }

    [Fact]
    public void ASquadLinesUpAlongATurnedHouseUntilItCollapses()
    {
        Vector2 across = Vector2.Normalize(new(2, 1));
        var walls = new GroundBox(new(20, 30), across, new(7, 3));
        var ground = new SquadSurroundings(null, [], [], [(5, walls, false)]);
        Vector2 start = walls.ToWorld(new(1, 5));
        var squad = new Squad(ground, start); squad.Wait(200);
        Vector2[] places = [.. Enumerable.Range(0, 4).Select(i => walls.ToLocal(squad.Place(i) + start))];
        Assert.All(places, static place => Assert.Equal(3 + SquadSurroundings.BodyRadius + .15f, place.Y, .15f));
        Assert.True(places.Max(static place => place.X) - places.Min(static place => place.X) > 4);
        Assert.True(ground.IsInside(walls.Middle));
        ground.Update(new(), [5]);
        Assert.False(ground.IsInside(walls.Middle));
        Assert.False(ground.TryFindCover(start, out _));
    }

    [Fact]
    public void NobodyWalksThroughAHouse()
    {
        SquadSurroundings house = new SquadSurroundings(null, [GroundBox.Of(new AxisAlignedBounds(new(1, 0, 10), new(9, 6, 20)))], []), inside = new SquadSurroundings(null, [GroundBox.Of(new AxisAlignedBounds(new(1.02f, 0, 10.02f), new(8.98f, 6, 19.98f)))], []);
        var squad = new Squad(house);
        for (int tick = 0; tick < 200; tick++)
        {
            squad.March(new(0, 4), 1);
            for (int i = 0; i < 4; i++) Assert.False(inside.IsInside(squad.Place(i) + squad.Position), $"{tick}: {i}");
        }
    }

    [Theory]
    [InlineData(100, 4)]
    [InlineData(75.1, 4)]
    [InlineData(75, 3)]
    [InlineData(50, 2)]
    [InlineData(26, 2)]
    [InlineData(25, 1)]
    [InlineData(.1, 1)]
    [InlineData(0, 0)]
    public void TheNumberOfSoldiersFollowsFromHealth(double health, int expected)
    {
        Assert.Equal(expected, SquadSoldiers.Strength(health, 100));
        for (uint seed = 0; seed < 30; seed++)
        {
            Assert.Equal(expected, Enumerable.Range(0, 4).Count(i => SquadSoldiers.Stands(i, expected, seed)));
            // Whoever stands in a weaker squad also stands in a stronger one.
            for (int i = 0; i < 4 && expected < 4; i++) Assert.True(!SquadSoldiers.Stands(i, expected, seed) || SquadSoldiers.Stands(i, expected + 1, seed));
            Assert.True(expected == 0 || SquadSoldiers.Stands(0, expected, seed));
        }
    }

    [Fact]
    public void LossesFallAndReinforcementsWalkUp()
    {
        var squad = new Squad(new(null, [], [])) { Strength = 2 };
        squad.Wait(5);
        Assert.Equal(2, squad.Present);
        squad.Strength = 1; squad.Wait(1);
        Assert.Equal(1, squad.Present);
        squad.Strength = 4; squad.Wait(1);
        Assert.Equal(4, squad.Present);
        Assert.Equal(3, squad.Soldiers.All.ToArray().Count(static soldier => soldier.Place.Y < -2));
        squad.Wait(120);
        Assert.True(squad.Soldiers.All.ToArray().All(static soldier => soldier.Velocity == Vector2.Zero));
    }

    [Fact]
    public void UnderFireThePairsMoveInTurns()
    {
        var squad = new Squad(new(null, [], [])) { Input = Live with { Posture = InfantryPosture.Suppressed } };
        int alone = 0;
        for (int tick = 0; tick < 200; tick++)
        {
            squad.March(new(0, 1.5f), 1);
            bool[] still = [.. squad.Soldiers.All.ToArray().Select(static soldier => soldier.Velocity.Length() < .1f)];
            if (tick > 40 && still[0] != still[1] && still[0] == still[2] && still[1] == still[3]) alone++;
            Assert.All(squad.Soldiers.All.ToArray(), static soldier => Assert.InRange(soldier.Place.Length(), 0, SquadSoldiers.MostDistance + .01f));
        }
        Assert.True(alone > 60, $"{alone} ticks");
    }

    [Theory]
    [InlineData(0, 1.5f)]
    [InlineData(0, 7.2f)]
    [InlineData(1.2f, 4)]
    public void SolesStayInTheirPlaceWhileEveryoneFindsHisOwnWay(float turning, float speed)
    {
        var squad = new Squad(new(null, [], []));
        InfantryStepTests.Soles soles = new(), all = new();
        squad.Wait(10);
        float heading = 0;
        for (int tick = 0; tick < 140; tick++)
        {
            (InfantryAnimationPose before, Vector2 from, float yaw) = (squad.Pose, squad.Position, squad.Yaw);
            bool moves = tick is > 10 and < 90;
            if (moves) heading += turning * (float)Tick;
            squad.Yaw = heading;
            squad.March(moves ? SquadMovement.Turned(new(0, speed), heading) : Vector2.Zero, 1);
            for (int frame = 0; frame < 3; frame++)
            {
                Vector2 place = Vector2.Lerp(from, squad.Position, frame / 3f);
                foreach (InfantryStepTests.Soles each in (InfantryStepTests.Soles[])[soles, all])
                    // Setting off and stopping mix two actions, so they are looked at apart from the even march.
                    if (each == all || tick is > 40 and < 88)
                        each.Follow(InfantryAnimationPose.Interpolate(before, squad.Pose, frame / 3f), new(place.X, 0, place.Y), Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw + (squad.Yaw - yaw) * frame / 3));
            }
        }
        Assert.True(soles.Contacts > 100);
        // In a tight curve a foot turns a little with the body.
        Assert.True(soles.TypicalSlide < (turning == 0 ? .05f : .12f), $"{soles.TypicalSlide} m, at most {soles.FarthestSlide} m, all {all.TypicalSlide} m");
    }

    [Fact]
    public void TheSameSquadAlwaysSpreadsOutInTheSameWay()
    {
        var one = new Squad(new(null, [], [])); var other = new Squad(new(null, [], []));
        foreach (Squad squad in (Squad[])[one, other]) { squad.Wait(10); squad.March(new(2, 3), 50); squad.Wait(30); }
        Assert.Equal(one.Soldiers.All.ToArray(), other.Soldiers.All.ToArray());
    }

    /// <summary>One squad that is moved by hand.</summary>
    private sealed class Squad(SquadSurroundings ground, Vector2 start = default)
    {
        private int _tick;
        private SquadSoldiers? _soldiers;
        internal Vector2 Position { get; private set; } = start;
        internal float Yaw { get; set; }
        private float _yaw;
        internal int Strength { get; set; } = 4;
        internal InfantryActionInput Input { get; set; } = Live;
        internal SquadSoldiers Soldiers => _soldiers!;
        internal int Present => Soldiers.All.ToArray().Count(static soldier => soldier.IsPresent);
        internal InfantryAnimationPose Pose => new(true, InfantryAction.Idle, 0, true) { Soldiers = _soldiers };
        /// <summary>Metres from the middle of the squad, on the map.</summary>
        internal Vector2 Place(int soldier) => SquadMovement.Turned(Soldiers[soldier].Place, Yaw);
        internal void Wait(int ticks) => March(Vector2.Zero, ticks);
        internal void March(Vector2 velocity, int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                Vector2 old = Position; Position += velocity * (float)Tick;
                _soldiers = SquadMovement.Advance(_soldiers, new(old.X, 0, old.Y), Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yaw),
                    new(new(Position.X, 0, Position.Y), Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw), Position - old, _tick * Tick, _soldiers is null ? 0 : Tick, Strength, 77, Input, -1), ground);
                _yaw = Yaw; _tick++;
            }
        }
    }
}
