using System.Numerics;
using System.Text.RegularExpressions;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed partial class UnitRolesTests
{
    private static readonly UnitId SnowPatrol = new(900);

    // Definitions and the places that want one particular unit, such as lessons, reports and staged pictures.
    private static readonly string[] MayName =
    [
        "UnitDefinitions.cs", "DirectorateContent.cs", "UnitPresentations.cs",
    ];

    // The computer opponent still counts and orders units by ID. It follows with its own change.
    private static readonly string[] StillToDo =
    [
        "SkirmishOpponentSystem.cs", "SkirmishAssaultAssembly.cs", "SkirmishAssaultEscort.cs", "SkirmishMachineGuns.cs", "SkirmishParkedGuards.cs",
        "SkirmishProgressionDiagnostics.cs", "SkirmishRaidPlanner.cs", "SkirmishSiege.cs", "SkirmishTransports.cs",
    ];

    [Fact]
    public void NoRuleComparesAUnitWithAFixedId()
    {
        string source = Path.Combine(RepositoryRoot(), "src");
        string[] found = [.. Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(static path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(static path => !path.EndsWith("ReferenceScene.cs", StringComparison.Ordinal) && !path.EndsWith("Capture.cs", StringComparison.Ordinal))
            .Where(static path => Comparison().IsMatch(File.ReadAllText(path))).Select(Path.GetFileName).OfType<string>().Except(MayName).Order(StringComparer.Ordinal)];
        Assert.Equal([], found.Except(StillToDo));
        // A file without a comparison leaves the list, so that it cannot come back unnoticed.
        Assert.Equal([], StillToDo.Except(found));
    }

    [Fact]
    public void EveryUnitOfTheGameHasRolesThatAnswerByIdAsWell()
    {
        foreach (UnitDefinition unit in DirectorateContent.CreateUnitCatalog().Definitions)
        {
            Assert.NotEqual(UnitRole.None, unit.Roles);
            Assert.Equal(unit.Roles, UnitRoles.Of(unit.Id));
            Assert.Equal(unit.Soldiers, UnitRoles.SoldiersOf(unit.Id));
            Assert.Equal(unit.Roles, new UnitIdentity(unit.Id, unit.Faction).Roles);
        }

        Assert.Equal(UnitRole.None, UnitRoles.Of(SnowPatrol));
        Assert.Equal(UnitRole.None, UnitRoles.Of(default));
    }

    [Fact]
    public void ARoleThatDoesNotFitTheValuesIsRejected()
    {
        UnitDefinitionCatalog units = DirectorateContent.CreateUnitCatalog();
        Assert.Throws<InvalidOperationException>(() => (units[UnitIds.RifleSquad] with { Roles = UnitRole.None }).Validate());
        Assert.Throws<InvalidOperationException>(() => (units[UnitIds.RifleSquad] with { Soldiers = 0 }).Validate());
        Assert.Throws<InvalidOperationException>(() => (units[UnitIds.MainBattleTank] with { Roles = UnitRole.Infantry, Soldiers = 4 }).Validate());
        Assert.Throws<InvalidOperationException>(() => (units[UnitIds.CargoTruck] with { Roles = UnitRole.SupplyTruck }).Validate());
        Assert.Throws<InvalidOperationException>(() => (units[UnitIds.ScoutVehicle] with { Roles = UnitRole.CargoTruck }).Validate());
    }

    /// <summary>This unit exists only here. No other file of the game knows it.</summary>
    [Fact]
    public void ANewUnitIsBuiltTreatedSavedAndDestroyedFromItsDefinitionAlone()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 688);
        MatchComposition basis = settings.Composition;
        UnitDefinition patrol = basis.Content.Units[UnitIds.RifleSquad] with
        {
            Id = SnowPatrol, Key = "test.unit.snow_patrol", DisplayName = "Snow Patrol", ProductionTicks = 5,
            Roles = UnitRole.Infantry | UnitRole.Engineer, Soldiers = 5
        };
        PlayerId player = new(1);
        EntityId facility = default;
        MatchComposition composition = basis with
        {
            Key = "snow-patrol", Identity = null,
            Content = basis.Content with { Units = new([.. basis.Content.Units.Definitions, patrol]) },
            CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
            {
                SkirmishStartingBase result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
                if (start.Player != player) return result;
                InventoryId input = inventories.CreateInventory(new InventorySpecification(1000));
                foreach (UnitResourceCost cost in patrol.Costs) Assert.True(inventories.Add(input, cost.ResourceId, cost.Quantity).Succeeded);
                facility = entities.CreateEntity();
                Vector3 place = start.CommandCorePosition + new Vector3(0, 0, 90);
                entities.AddComponent(facility, new WorldTransform(place, Quaternion.Identity, new Vector3(10)));
                entities.AddComponent(facility, new PowerNetworkMembership(new(9_000)));
                entities.AddComponent(facility, new PowerGenerator(20));
                entities.AddComponent(facility, new PowerConsumer(demand: 10));
                entities.AddComponent(facility, new UnitProductionFacility(input, UnitProductionCapability.Infantry, player, new Vector3(0, 0, 12), SimulationTick.Zero));
                entities.AddComponent(entities.CreateEntity(), new UnitProductionRequest(facility, SnowPatrol, ProductionPriority.Normal, SimulationTick.Zero));
                return result;
            }
        };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        settings = settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) };
        using var match = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        EntityRegistry world = match.Simulation.Entities;
        Assert.Equal(UnitProductionBlockReason.None, world.GetComponent<UnitProductionFacility>(facility).BlockReason);
        EntityId squad = Assert.Single(Patrols(world));
        Assert.Equal(5, world.GetComponent<UnitIdentity>(squad).Soldiers);
        Assert.True(ObstacleClearing.IsEngineer(world, squad));
        Assert.True(GarrisonRules.CanEnter(world, squad));
        Assert.True(FieldWork.WorkOf(world, squad) > 0);

        world.SetComponent(squad, new HealthState(patrol.MaximumHealth * .5, patrol.MaximumHealth));
        Assert.True(FieldMedicineRules.IsHurtInfantry(world, squad, out HealthState hurt));
        Assert.Equal(.6, FieldMedicineRules.HealthOfTheStanding(5, hurt) / patrol.MaximumHealth, 6);
        world.SetComponent(squad, HealthState.Full(patrol.MaximumHealth));

        var save = MatchPersistenceService.CaptureSave(match);
        using MatchRuntime restored = MatchPersistenceService.Restore(MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(save)), Resolve);
        Assert.Equal(world.GetComponent<UnitIdentity>(squad), restored.Simulation.Entities.GetComponent<UnitIdentity>(Assert.Single(Patrols(restored.Simulation.Entities))));

        match.Services.CombatRuntime.QueueDamage(squad, squad, EntityId.Invalid, patrol.WeaponId, world.GetComponent<WorldTransform>(squad).Position, Vector3.UnitZ, new DamagePayload(10_000));
        match.Simulation.RunTicks(5, TestContext.Current.CancellationToken);
        Assert.False(world.IsAlive(squad));
    }

    private static EntityId[] Patrols(EntityRegistry world) =>
        All(world).Where(unit => world.GetComponent<UnitIdentity>(unit).UnitId == SnowPatrol).ToArray();

    private static List<EntityId> All(EntityRegistry world)
    {
        List<EntityId> units = [];
        foreach (EntityId unit in world.Query<UnitIdentity>(QueryIterationOrder.StableByEntityIndex)) units.Add(unit);
        return units;
    }

    private static string RepositoryRoot()
    {
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path is not null; path = path.Parent)
            if (File.Exists(Path.Combine(path.FullName, "ForgeLine.sln"))) return path.FullName;
        throw new DirectoryNotFoundException("ForgeLine.sln was not found.");
    }

    [GeneratedRegex(@"(==|!=|\bis\b|\bor\b)\s*UnitIds\.\w+|UnitIds\.\w+\s*(==|!=)")]
    private static partial Regex Comparison();
}
