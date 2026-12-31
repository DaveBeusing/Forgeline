using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.Presentation.Vehicles;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class GunshipViewTests
{
    private const int Crew = 55, Missiles = 56, Rockets = 57, Gun = 58, Hover = 59, Run = 60;

    [Fact]
    public void TheRingChoosesTheWeaponAndTheKindOfAttack()
    {
        using var scene = new AirLiftViewTests.Scene();
        EntityId unit = scene.Unit(UnitIds.Gunship, new(0, 0, 30)), tank = scene.Unit(UnitIds.MainBattleTank, new(0, 0, 60));
        scene.Interaction.SetSelection([tank]);
        for (int item = Crew; item <= Run; item++) Assert.Equal((false, "NO GUNSHIP"), scene.Button(item));
        scene.Interaction.SetSelection([unit, tank]);
        Assert.Equal([false, true, true, true, false, true], Enumerable.Range(Crew, 6).Select(item => scene.Button(item).Enabled));
        scene.Send(PlayerActionRequest.SetGunship([unit, tank], GunshipWeapon.Rockets, null));
        scene.Send(PlayerActionRequest.SetGunship([unit, tank], null, GunshipAttack.Run));
        Assert.Equal([true, true, false, true, true, false], Enumerable.Range(Crew, 6).Select(item => scene.Button(item).Enabled));
        Assert.Equal((GunshipWeapon.Rockets, GunshipAttack.Run), (scene.Entities.GetComponent<Gunship>(unit).Weapon, scene.Entities.GetComponent<Gunship>(unit).Attack));
    }

    [Fact]
    public void ItsStatusCountsWhatIsLeft()
    {
        using var scene = new AirLiftViewTests.Scene();
        EntityId unit = scene.Unit(UnitIds.Gunship, new(0, 0, 30)), tank = scene.Unit(UnitIds.MainBattleTank, new(0, 0, 60));
        scene.Entities.SetComponent(unit, scene.Entities.GetComponent<Gunship>(unit) with { Missiles = 8, Rockets = 24, Rounds = 300 });
        Assert.Equal("8 MISSILES / 24 ROCKETS / 300 ROUNDS", GunshipText.StatusOf(scene.Entities, unit));
        scene.Entities.SetComponent(unit, scene.Entities.GetComponent<Gunship>(unit) with { Missiles = 6, Step = GunshipStep.Covered });
        Assert.Equal("BEHIND COVER / 6 MISSILES / 24 ROCKETS / 300 ROUNDS", GunshipText.StatusOf(scene.Entities, unit));
        Assert.Empty(GunshipText.StatusOf(scene.Entities, tank));
    }

    [Fact]
    public void MissilesAndRocketsLeaveBothWings()
    {
        foreach ((WeaponId weapon, ulong interval) in new[] { (DirectorateContent.WeaponIds.AirMissile, 40UL), (DirectorateContent.WeaponIds.Rockets, 5UL) })
        {
            Vector3 first = GunshipView.WingMuzzle(weapon, new SimulationTick(interval)), second = GunshipView.WingMuzzle(weapon, new SimulationTick(interval * 2));
            Assert.Equal(first.X, -second.X);
            Assert.InRange(MathF.Abs(first.X), 1.5f, 2.5f);
        }
    }

    [Fact]
    public void TheDiscsStandWhereTheRotorsAre()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "ForgeLine.sln"))) root = Path.GetDirectoryName(root);
        using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "assets/source/units/directorate/helicopters/gunship.asset.json")));
        RotorDisc[] discs = UnitPresentationCatalog.Get(UnitIds.Gunship).Aircraft!.Value.Discs!;
        Vector3 size = DirectorateContent.CreateUnitCatalog()[UnitIds.Gunship].VisualScale;
        string[] rotors = ["motion_main_rotor", "motion_tail_rotor"];
        for (int i = 0; i < rotors.Length; i++)
        {
            var socket = file.RootElement.GetProperty("sockets").EnumerateArray().Single(item => item.GetProperty("name").GetString() == rotors[i]);
            Vector3 hub = new Vector3(socket.GetProperty("x").GetSingle(), socket.GetProperty("y").GetSingle(), socket.GetProperty("z").GetSingle()) * size;
            Assert.InRange(Vector3.Distance(hub, discs[i].Hub), 0, .02f);
        }
    }

    [Theory]
    [InlineData(VisualReferenceSceneKind.GunshipHover)]
    [InlineData(VisualReferenceSceneKind.GunshipRun)]
    public void ScenesShowTheFightOfAMatch(VisualReferenceSceneKind kind)
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(kind, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));
        RenderInstance[] instances = scene.Snapshot.Instances.ToArray();
        Assert.Equal(2, instances.Count(static item => item.UnitFeature.Unit == UnitIds.Gunship));
        Assert.Contains(instances, static item => item.UnitFeature.Unit == UnitIds.MainBattleTank);
    }

    [Fact]
    public void EveryTextAboutGunshipsHasWordsInBothLanguages()
    {
        var before = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            foreach (string culture in (string[])["en", "de"])
            {
                System.Globalization.CultureInfo.CurrentUICulture = new(culture);
                string[] items = ["CREW CHOOSES THE WEAPON", "MISSILES ONLY", "ROCKETS ONLY", "NOSE GUN ONLY", "ATTACK FROM HOVER", "ATTACK IN RUNS"];
                foreach (string label in items.Concat(items.Select(static item => "Ring." + item)).Concat(["RISES FOR THE SHOT", "BEHIND COVER", "FLIES A RUN", "LEAVES AIR DEFENCE", "AIR DEFENCE IN THE WAY", "MISSILES", "ROCKETS", "ROUNDS", "GUNSHP"]))
                    Assert.NotEqual(label, HudText.Get(label));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = before; }
    }
}
