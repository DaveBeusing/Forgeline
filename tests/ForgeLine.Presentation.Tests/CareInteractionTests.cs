using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Presentation.Squads;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class CareInteractionTests
{
    private static readonly PlayerId Blue = new(1);

    [Fact]
    public void TheRingSendsHurtSquadsForNewSoldiersAndTheirBadgeCountsThem()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
        EntityId vehicle = Unit(UnitIds.InfantryFightingVehicle, new(0, 0, 40)), squad = Unit(UnitIds.RifleSquad, new(0, 0, 90));
        var interaction = new PresentationInteractionState();
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: match.Intelligence, weapons: match.Services.Weapons, artilleryWeapons: match.Services.ArtilleryWeapons);
        match.Simulation.RegisterTickObserver(gateway);

        Assert.False(Offered(Select(squad)));
        double full = entities.GetComponent<HealthState>(squad).Maximum;
        entities.SetComponent(squad, new HealthState(full * .4, full));
        Assert.True(Offered(Select(squad, vehicle)));
        Assert.False(Offered(Select(vehicle)));
        Assert.Empty(Select(squad).Care.Squads);
        Assert.True(PlayerActionRequestDispatcher.TryDispatch(PlayerActionRequest.ReinforceSquads([squad, vehicle]), Blue, gateway, match.Simulation.CurrentTick, out PlayerCommandSubmissionReceipt receipt) && receipt.Accepted);
        match.Simulation.AdvanceOneTick();
        CareView badge = Assert.Single(Select().Care.Squads);
        Assert.Equal((squad, CareKind.OnTheWay, 2, 4), (badge.Squad, badge.Kind, badge.Standing, badge.Full));
        var seen = new HashSet<CareKind>();
        for (int tick = 0; tick < 1200 && entities.HasComponent<ReinforceOrder>(squad); tick++)
            foreach (CareView view in Select().Care.Squads) seen.Add(view.Kind);
        Assert.Contains(CareKind.NewSoldiers, seen);
        Assert.Equal(full, entities.GetComponent<HealthState>(squad).Current);
        Select();
        Assert.Empty(Select().Care.Squads);

        EntityId Unit(UnitId kind, Vector3 offset)
        {
            Vector3 place = home + offset;
            Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, Blue);
        }
        PresentationSnapshot Select(params EntityId[] selection)
        {
            interaction.SetSelection(selection);
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }
        static bool Offered(PresentationSnapshot snapshot) => PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, 25, snapshot.PlayerActions).CanActivate;
    }

    [Fact]
    public void AMedicWalksBackwardsWithTheWoundedAndThenKneelsBesideThem()
    {
        var ground = new SquadSurroundings(null, [], []);
        SquadSoldiers? soldiers = null;
        Vector2 at = default;
        float yaw = 0, earlier = 0;
        Go(20, 0, MedicPhase.Going);
        Assert.False(soldiers![1].IsPresent);

        // Pulled to the right (-X), while the unit turns into that direction.
        for (int tick = 0; tick < 100; tick++)
        {
            yaw = MathF.Max(yaw - .15f, -MathF.PI / 2);
            Go(1, 1.6f, MedicPhase.Dragging);
            if (tick < 30) continue;
            Assert.Equal(InfantryAction.StepBack, soldiers[0].Pose.Action);
            Assert.Equal(InfantryAction.LauncherAim, soldiers[1].Pose.Action);
            Vector2 between = World(1) - World(0);
            Assert.Equal(1.1f, between.Length(), .05f);
            // The wounded soldier is behind, seen in the direction of the way.
            Assert.True(between.X > 1);
        }

        Vector2 lies = World(1);
        float look = yaw + soldiers[1].Turn;
        Go(70, 0, MedicPhase.Treating);
        Assert.Equal(lies, World(1), (a, b) => Vector2.Distance(a, b) < .01f);
        Assert.Equal(0, MathF.IEEERemainder(yaw + soldiers[1].Turn - look, MathF.Tau), .001f);
        Assert.Equal(InfantryAction.LauncherAim, soldiers[0].Pose.Action);
        Vector2 way = lies - World(0);
        Assert.InRange(way.Length(), .4f, .9f);
        Assert.True(MathF.Abs(MathF.IEEERemainder(MathF.Atan2(way.X, way.Y) - yaw - soldiers[0].Turn, MathF.Tau)) < .5f);

        Go(1, 0, MedicPhase.None);
        Assert.False(soldiers[1].IsPresent);
        Go(60, 1.6f, MedicPhase.None);
        Assert.Equal(InfantryAction.Walk, soldiers[0].Pose.Action);

        // Without any cover nearby the medic starts where he is.
        soldiers = null;
        Go(10, 0, MedicPhase.Going);
        Go(60, 0, MedicPhase.Treating);
        Assert.Equal(.55f, Vector2.Distance(World(0), World(1)), .12f);
        Assert.Equal(MathF.PI / 2, MathF.Abs(MathF.IEEERemainder(soldiers![1].Turn - soldiers[0].Turn, MathF.Tau)), .3f);

        Vector2 World(int soldier) => at + SquadMovement.Turned(soldiers![soldier].Place, yaw);
        void Go(int ticks, float speed, MedicPhase care)
        {
            for (int tick = 0; tick < ticks; tick++)
            {
                Vector2 old = at, way = new Vector2(-speed * .05f, 0);
                at += way;
                Quaternion turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
                soldiers = SquadMovement.Advance(soldiers, new(old.X, 0, old.Y), Quaternion.CreateFromAxisAngle(Vector3.UnitY, earlier),
                    new(new(at.X, 0, at.Y), turned, way, tick * .05, .05, 1, SquadSoldiers.CrewSeed(77, 1), new InfantryActionInput(true, false, false, false, false, 0, false, InfantryPosture.Standing), -1) { Crew = 1, Care = care }, ground);
                earlier = yaw;
            }
        }
    }

    [Fact]
    public void EveryBadgeHasATextInBothLanguages()
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        var seen = new HashSet<string>();
        try
        {
            foreach (string language in (string[])["en", "de"])
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                foreach (CareKind kind in Enum.GetValues<CareKind>())
                {
                    string text = CareText.Of(new(EntityId.Invalid, default, 1, kind, 2, 4));
                    Assert.True(seen.Add(text), text);
                    Assert.Contains("2/4", text, StringComparison.Ordinal);
                    Assert.DoesNotContain(kind.ToString(), text, StringComparison.Ordinal);
                }
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
