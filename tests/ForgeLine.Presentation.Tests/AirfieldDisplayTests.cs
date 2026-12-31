using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class AirfieldDisplayTests
{
    private static readonly PlayerId Player = new(1), Enemy = new(2);

    [Fact]
    public void TheOwnerReadsWhatHappensOnTheField()
    {
        var entities = new EntityRegistry();
        EntityId own = Field(Player), other = Field(Enemy);
        Assert.Equal("RUNWAY FREE / ALL STANDS FREE", Read());

        EntityId landing = Add(Player, AircraftStep.Landing, AircraftWait.None, own, 0), hungry = Add(Player, AircraftStep.Service, AircraftWait.Fuel, own, 1), ready = Add(Player, AircraftStep.Ready, AircraftWait.None, own, 2);
        EntityId circling = Add(Player, AircraftStep.Queued, AircraftWait.Stand, EntityId.Invalid, 0);
        Add(Enemy, AircraftStep.Queued, AircraftWait.Stand, EntityId.Invalid, 0);
        entities.SetComponent(own, entities.GetComponent<Airfield>(own) with { Runway = landing, Stand0 = landing, Stand1 = hungry, Stand2 = ready, Craters = 1 });
        Assert.Equal("AIRCRAFT LANDING / 1 HOLE / 3 OF 4 STANDS TAKEN / 1 READY TO START / NO START WITHOUT FUEL / 1 WAITING FOR A STAND", Read());

        entities.SetComponent(own, entities.GetComponent<Airfield>(own) with { Craters = 3 });
        Assert.StartsWith("RUNWAY CLOSED / 3 HOLES / 3 OF 4", Read(), StringComparison.Ordinal);
        Assert.Equal("RUNWAY FREE / ALL STANDS FREE / 1 WAITING FOR A STAND", AirfieldText.Describe(Assert.Single(AirfieldText.Capture(entities, Enemy))));

        Assert.Equal("LANDING", AirfieldText.StatusOf(entities, landing));
        Assert.Equal("IN SERVICE / NO START WITHOUT FUEL", AirfieldText.StatusOf(entities, hungry));
        Assert.Equal("CIRCLES AT THE AIRFIELD / STANDS TAKEN", AirfieldText.StatusOf(entities, circling));
        Assert.Equal(string.Empty, AirfieldText.StatusOf(entities, other));

        string Read() => AirfieldText.Describe(Assert.Single(AirfieldText.Capture(entities, Player)));

        EntityId Field(PlayerId owner)
        {
            EntityId field = entities.CreateEntity();
            entities.AddComponent(field, new Airfield(default, owner, false, default, default, default, default, default));
            return field;
        }

        EntityId Add(PlayerId owner, AircraftStep step, AircraftWait wait, EntityId field, int stand)
        {
            EntityId unit = entities.CreateEntity();
            entities.AddComponent(unit, new ControllableEntity(owner, ControllableEntityCategory.Unit));
            entities.AddComponent(unit, new Aircraft(step, wait, field, stand, default, 0, 0, true, false));
            return unit;
        }
    }

    [Fact]
    public void EveryTextHasWordsInBothLanguages()
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            var entities = new EntityRegistry();
            EntityId unit = entities.CreateEntity();
            entities.AddComponent(unit, default(Aircraft));
            var texts = new HashSet<string>();
            foreach (AircraftStep step in Enum.GetValues<AircraftStep>())
                foreach (AircraftWait wait in Enum.GetValues<AircraftWait>())
                {
                    entities.SetComponent(unit, new Aircraft(step, wait, default, 0, default, 0, 0, false, false));
                    texts.UnionWith(AirfieldText.StatusOf(entities, unit).Split(" / "));
                    foreach (int craters in (ReadOnlySpan<int>)[0, 1, 2]) texts.UnionWith(AirfieldText.Describe(new(default, 3, 1, 2, craters, step, wait)).Split(" / "));
                }

            texts.Remove(string.Empty);
            foreach (string language in (ReadOnlySpan<string>)["en-US", "de-DE"])
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                Assert.All(texts, static text => Assert.NotEqual(text, HudText.Say(text)));
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void ThePlanShowsTheWayToLandAndOtherPlaces()
    {
        VisualReferenceScene scene = Scene(VisualReferenceSceneKind.AirfieldPlan);
        BuildingPlacementPreviewReadModel plan = Assert.IsType<BuildingPlacementPreviewReadModel>(scene.Snapshot.PlacementPreview);
        Assert.True(plan.Preview.IsValid);
        Assert.InRange(plan.Airfield!.Sites.Count, 2, 4);
        Assert.All(plan.Airfield.Sites, static site => Assert.True(site.IsValid));
        Assert.Contains(scene.Overlay!.Draw.Labels, label => label.Text == HudText.Get("Placement.Landing"));
        Assert.Contains(scene.Overlay.Draw.Labels, label => label.Text == HudText.Get("Placement.Suitable"));
    }

    [Fact]
    public void HolesLieOnTheRunwayUntilTheyAreFilled()
    {
        VisualReferenceScene scene = Scene(VisualReferenceSceneKind.Airfield);
        AirfieldView view = Assert.Single(scene.Snapshot.Airfields);
        Assert.Equal((2, false), (view.Craters, view.IsOpen));
        GroundMark[] holes = [.. scene.Snapshot.GroundMarks.Chunks.SelectMany(static chunk => chunk.Marks.ToArray())];
        Assert.Equal(2, holes.Length);
        // Both lie at the same height, on the deck, and the one that is half filled is smaller.
        Assert.Equal(holes[0].Position.Y, holes[1].Position.Y);
        Assert.True(holes[0].Position.Y > scene.Target.Y + AirfieldGeometry.DeckMeters);
        Assert.True(holes[0].RadiusMeters > holes[1].RadiusMeters && holes[0].Strength > holes[1].Strength);
        Assert.All(holes, static hole => hole.Validate());
    }

    [Fact]
    public void TheMarksStayTheSameWhileNothingChanges()
    {
        var entities = new EntityRegistry();
        var marks = new RunwayCraterMarks();
        GroundMarkSnapshot ground = new([new(0, 0, [new(GroundMarkKind.Scorch, Vector3.Zero, Vector3.UnitY, 2, .5f)])], 1) { Tracks = [new(0, 0, [])] };
        Assert.Same(ground, marks.With(ground, entities, static _ => true));

        EntityId field = entities.CreateEntity(), hole = entities.CreateEntity();
        entities.AddComponent(field, new Airfield(default, Enemy, false, default, default, default, default, default));
        entities.AddComponent(field, new WorldTransform(new(100, 5, 100), Quaternion.Identity, Vector3.One));
        entities.AddComponent(hole, new RunwayCrater(field, new(AirfieldGeometry.RunwayX, 10), 0, default));
        Assert.Same(ground, marks.With(ground, entities, static _ => false));
        GroundMarkSnapshot first = marks.With(ground, entities, static _ => true);
        Assert.Equal(2, first.Count);
        Assert.Same(ground.Chunks[0], first.Chunks[0]);
        Assert.Same(ground.Tracks, first.Tracks);
        Assert.Equal(GroundMarkChunk.OnBuildings, first.Chunks[1].X);
        Assert.Same(first, marks.With(ground, entities, static _ => true));
        entities.SetComponent(hole, entities.GetComponent<RunwayCrater>(hole) with { Filled = .01 });
        Assert.Same(first, marks.With(ground, entities, static _ => true));
        entities.SetComponent(hole, entities.GetComponent<RunwayCrater>(hole) with { Filled = .5 });
        Assert.NotSame(first, marks.With(ground, entities, static _ => true));
    }

    [Fact]
    public void TheGalleryShowsAModelForEveryState()
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.AirfieldStates, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()), includeHiddenEnemy: false);
        BuildingFeaturePresentationMetadata[] shown = [.. scene.Snapshot.Instances.ToArray().Select(static item => item.BuildingFeature).Where(static item => item.Building == BuildingIds.Airfield)];
        Assert.Equal(8, shown.Select(static item => item.State).Distinct().Count());
        Assert.All(shown, static item => Assert.Contains("directorate.airfield", BuildingPresentationCatalog.ResolveMeshAssetId(item, BuildingAssetLod.Lod0), StringComparison.Ordinal));
    }

    private static VisualReferenceScene Scene(VisualReferenceSceneKind kind) =>
        VisualReferenceScene.Create(kind, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));
}
