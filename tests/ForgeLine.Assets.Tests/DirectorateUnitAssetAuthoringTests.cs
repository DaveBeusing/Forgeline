using System.Numerics;
using System.Text.Json;
using ForgeLine.AssetCompiler;
using ForgeLine.Assets;
using Xunit;

namespace ForgeLine.Assets.Tests;

public sealed class DirectorateUnitAssetAuthoringTests
{
    private static readonly string[] InfantryLodSuffixes = ["", ".lod1", ".lod2"];
    private static readonly UnitAssetExpectation[] Units =
    [
        new(
            "rifle_squad",
            ["weapon_muzzle"]),
        new(
            "scout_vehicle",
            ["weapon_muzzle", "sensor_origin"]),
        new("patrol_vehicle", ["turret_pivot", "gun_pivot", "weapon_muzzle", "ramp"]),
        new(
            "main_battle_tank",
            ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor"]),
        new(
            "self_propelled_artillery",
            ["gun_pivot", "weapon_muzzle", "recoil_anchor"]),
        new("infantry_fighting_vehicle", ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor", "ramp"]),
        new("flak_tank", ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor"]),
        new("air_defence_launcher", ["turret_pivot", "gun_pivot", "weapon_muzzle", "sensor_origin"]),
        new("recon_drone", ["sensor_origin"]),
        new("attack_drone", ["sensor_origin"]),
        new("jamming_vehicle", ["sensor_origin"]),
        new("transport_helicopter", ["sensor_origin", "weapon_muzzle"]),
        new("gunship", ["sensor_origin", "weapon_muzzle"]),
        new(
            "cargo_truck",
            ["cargo_load"]),
        new(
            "supply_truck",
            ["cargo_load", "supply_transfer"]),
        new("troop_truck", ["ramp"]),
        new("armoured_carrier", ["turret_pivot", "gun_pivot", "weapon_muzzle", "ramp"]),
        new("missile_carrier", ["turret_pivot", "gun_pivot", "weapon_muzzle"]),
        new("light_tank", ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor"]),
        new("assault_tank", ["turret_pivot", "gun_pivot", "weapon_muzzle", "recoil_anchor"])
    ];

    [Fact]
    public void DirectorateVerticalSliceUnitFamiliesCompileWithLodsCollisionSocketsAndSymbols()
    {
        string repositoryRoot =
            FindRepositoryRoot();
        string runtimeRoot =
            Path.Combine(
                Path.GetTempPath(),
                "forgeline-directorate-units-" +
                Guid.NewGuid().ToString("N"));

        try
        {
            AssetCompilationResult result =
                ProductionAssetFixture.CompileTo(runtimeRoot);

            Assert.True(
                result.Success,
                string.Join(
                    Environment.NewLine,
                    result.Diagnostics.Select(
                        static diagnostic =>
                            $"{diagnostic.Code}: {diagnostic.Message}")));

            RuntimeAssetCatalog catalog =
                RuntimeAssetCatalog.Load(
                    runtimeRoot);
            ProductionAssetFixture.AssertCatalog(catalog, result);

            Assert.True(
                catalog.Contains(
                    AssetId.Parse(
                        "unit.directorate.main_battle_tank.turret")));

            RuntimeMeshData[] tankLods = [ReadTank(""), ReadTank(".turret"), ReadTank(".lod1"), ReadTank(".lod2")];
            Assert.True(tankLods[0].Indices.Count + tankLods[1].Indices.Count > tankLods[2].Indices.Count);
            Assert.True(tankLods[2].Indices.Count > tankLods[3].Indices.Count);
            Assert.All(tankLods, mesh =>
            {
                Assert.True(mesh.HasNormals && mesh.HasUv0 && mesh.HasTangents);
                Assert.Single(mesh.Sections);
                Assert.Equal("material.directorate.unit.main_battle_tank", Assert.Single(mesh.MaterialIds));
            });
            foreach (RuntimeMeshData mesh in new[] { tankLods[0], tankLods[2], tankLods[3] })
            {
                Assert.Equal(-.5f, mesh.Vertices.Min(v => v.Y), precision: 5);
                Assert.Equal(-.49f, mesh.Vertices.Min(v => v.X), precision: 5);
                Assert.Equal(.49f, mesh.Vertices.Max(v => v.X), precision: 5);
                Assert.Equal(-.43f, mesh.Vertices.Min(v => v.Z), precision: 5);
            }
            Assert.Equal(.64f, tankLods[1].Vertices.Max(v => v.Z), precision: 5);
            Assert.DoesNotContain(tankLods[1].Vertices, v => v.Z > .635f && MathF.Abs(v.X) < .008f && MathF.Abs(v.Y - .16f) < .008f);
            RuntimeAssetRecord tankRecord = catalog.Get(AssetId.Parse("unit.directorate.main_battle_tank"));
            Assert.Contains(tankRecord.Sockets, s => s.Name == "weapon_muzzle" && s.X == 0 && s.Y == .16f && s.Z == .64f);
            Assert.Contains(tankRecord.Sockets, s => s.Name == "turret_pivot" && s.Y == .10f && s.Z == .02f);
            Assert.Contains(tankRecord.Sockets, s => s.Name == "gun_pivot" && s.Y == .16f && s.Z == .10f);
            Assert.Contains(tankRecord.Sockets, s => s.Name == "recoil_anchor" && s.Y == .16f && s.Z == .16f);
            foreach (var part in tankRecord.MechanicalParts.Where(p => p.Motion == MechanicalMotionKind.Wheel))
            {
                AssetSocket pivot = Assert.Single(tankRecord.Sockets, s => s.Name == part.Socket);
                var vertices = tankLods[0].Indices.Skip(part.FirstIndex).Take(part.IndexCount)
                    .Select(i => tankLods[0].Vertices[(int)i]).ToArray();
                Assert.InRange(pivot.X, vertices.Min(v => v.X), vertices.Max(v => v.X));
                Assert.InRange(pivot.Y, vertices.Min(v => v.Y), vertices.Max(v => v.Y));
                Assert.InRange(pivot.Z, vertices.Min(v => v.Z), vertices.Max(v => v.Z));
            }
            Assert.Equal(10, tankRecord.MechanicalParts.Count(p => p.Motion == MechanicalMotionKind.Wheel));
            Assert.Equal(12, tankRecord.MechanicalParts.Count(p => p.Motion is MechanicalMotionKind.TrackRun or MechanicalMotionKind.TrackWrap));
            var turretRecord = catalog.Get(AssetId.Parse("unit.directorate.main_battle_tank.turret"));
            // The body, the gun, a hatch and two antennas.
            Assert.Equal(5, turretRecord.MechanicalParts.Count);
            Assert.Contains(turretRecord.Sockets, s => s.Name == "motion_cannon" && s.Y == .16f && s.Z == .10f);
            foreach (string state in new[] { ".damaged", ".critical", ".wreck" })
            {
                var mesh = ReadTank(state);
                Assert.True(mesh.HasUv0 && mesh.HasTangents);
                Assert.Single(mesh.Sections);
                if (state == ".wreck") Assert.True(mesh.Vertices.Max(v => v.Y) < tankLods[1].Vertices.Max(v => v.Y));
            }

            foreach (string family in new[] { "rifle_squad", "combat_engineer", "machine_gun_team", "anti_tank_team", "mortar_team", "field_medic", "recon_team", "marksman_team", "assault_squad", "drone_team", "air_defence_team" })
            {
                string id = "unit.directorate." + family;
                var primary = catalog.Get(AssetId.Parse(id));
                Assert.Equal("unit.directorate.rifle_squad.collision", primary.CollisionReference);
                Assert.Empty(primary.MechanicalParts);
                Assert.Equal("skin.directorate." + family, primary.SkinReference);
                var skinRecord = catalog.Get(AssetId.Parse(primary.SkinReference!));
                var skin = RuntimeSkinData.FromPayload(catalog.Read(AssetId.Parse(skinRecord.Id)).Payload);
                int joints = family switch { "rifle_squad" => 69, "combat_engineer" or "assault_squad" => 68, "machine_gun_team" or "drone_team" => 51, "mortar_team" => 52, "field_medic" or "recon_team" or "marksman_team" => 34, _ => 35 };
                Assert.Equal(joints, skin.Joints.Count); Assert.Equal(38, skinRecord.AnimationReferences.Count);
                // Every detail level moves with the same clips.
                foreach (string suffix in InfantryLodSuffixes)
                {
                    var levelRecord = catalog.Get(AssetId.Parse(catalog.Get(AssetId.Parse(id + suffix)).SkinReference!));
                    Assert.Equal(skinRecord.AnimationReferences, levelRecord.AnimationReferences);
                    var level = RuntimeSkinData.FromPayload(catalog.Read(AssetId.Parse(levelRecord.Id)).Payload);
                    foreach (string clipId in levelRecord.AnimationReferences)
                        Assert.Equal(joints, level.Bind(RuntimeAnimationData.FromPayload(catalog.Read(AssetId.Parse(clipId)).Payload)).Length);
                }
                // The muzzle sits at the tip of the first weapon.
                var weapon = skin.Joints.ToList().FindIndex(j => j.Name == (family is "anti_tank_team" or "mortar_team" or "air_defence_team" ? "member_0_launcher" : "member_0_weapon"));
                var muzzle = Assert.Single(skin.Sockets, s => s.Name == "weapon_muzzle");
                Assert.Equal(weapon, muzzle.Joint);
                Assert.Contains(skin.Mesh.Vertices, v => Vector3.Distance(new(v.X, v.Y, v.Z), muzzle.BindPosition) < .012f);
                int leftArm = skin.Joints.ToList().FindIndex(j => j.Name == "member_0_forearm_left");
                Assert.Contains(skin.Influences, v => v.A == leftArm && v.Weights.X > 0 || v.B == leftArm && v.Weights.Y > 0);
                Assert.Contains(primary.Sockets, socket => socket.Name == "weapon_muzzle" && Vector3.Distance(new(socket.X, socket.Y, socket.Z), muzzle.BindPosition) < .00001f);
                RuntimeMeshData[] lods = InfantryLodSuffixes.Select(suffix => RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse(id + suffix)).Payload)).ToArray();
                Assert.True(lods[0].Indices.Count > lods[1].Indices.Count && lods[1].Indices.Count > lods[2].Indices.Count);
                MechanicalMeshValidation.Validate(primary.MechanicalParts, primary.Sockets, lods[0].Indices.Count);
                Assert.All(lods, mesh =>
                {
                    Assert.True(mesh.HasNormals && mesh.HasUv0 && mesh.HasTangents);
                    Assert.Single(mesh.Sections);
                    Assert.Equal("material.directorate.unit.rifle_squad", Assert.Single(mesh.MaterialIds));
                    Assert.Equal(-.5f, mesh.Vertices.Min(vertex => vertex.Y), precision: 5);
                });
                foreach (string state in new[] { ".damaged", ".critical", ".wreck" })
                {
                    var mesh = RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse(id + state)).Payload);
                    Assert.True(mesh.HasNormals && mesh.HasUv0 && mesh.HasTangents);
                    if (state == ".wreck") Assert.True(mesh.Vertices.Max(vertex => vertex.Y) < -.35f);
                }
            }
            foreach (string family in new[] { "scout_vehicle", "patrol_vehicle", "self_propelled_artillery", "infantry_fighting_vehicle", "flak_tank", "air_defence_launcher", "cargo_truck", "supply_truck", "troop_truck", "armoured_carrier", "missile_carrier", "recon_drone", "attack_drone", "jamming_vehicle", "light_tank", "assault_tank", "transport_helicopter", "gunship" })
            {
                var wreck = RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse("unit.directorate." + family + ".wreck")).Payload);
                Assert.True(wreck.HasNormals && wreck.HasUv0 && wreck.HasTangents);
                Assert.Single(wreck.Sections);
                var intact = RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse("unit.directorate." + family + ".lod1")).Payload);
                if (family is "recon_drone" or "attack_drone" or "transport_helicopter" or "gunship") Assert.True(wreck.Vertices.Max(vertex => vertex.Y) < 0);
                else
                {
                    // A burnt-out shell has sunk onto its rims, but it keeps the shape and the parts of its vehicle. An open hatch may stand up a little, and an open door stands out at the side.
                    Assert.InRange(wreck.Vertices.Max(vertex => vertex.Y), intact.Vertices.Max(vertex => vertex.Y) - .5f, intact.Vertices.Max(vertex => vertex.Y) + .1f);
                    Assert.InRange(Extent(wreck, vertex => vertex.X) / Extent(intact, vertex => vertex.X), .75f, 1.45f);
                    Assert.InRange(Extent(wreck, vertex => vertex.Z) / Extent(intact, vertex => vertex.Z), .8f, 1.15f);
                    Assert.InRange(wreck.Indices.Count, intact.Indices.Count / 2, intact.Indices.Count * 2);
                    var far = RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse("unit.directorate." + family + ".wreck.lod1")).Payload);
                    Assert.True(far.Indices.Count < wreck.Indices.Count * .6f);
                    Assert.Equal("unit.directorate." + family + ".wreck.lod1", Assert.Single(catalog.Get(AssetId.Parse("unit.directorate." + family + ".wreck")).Lods).AssetId);
                }
            }

            static float Extent(RuntimeMeshData mesh, Func<RuntimeMeshVertex, float> axis) => mesh.Vertices.Max(axis) - mesh.Vertices.Min(axis);
            RuntimeMeshData ReadTank(string suffix) => RuntimeMeshData.FromPayload(
                catalog.Read(AssetId.Parse("unit.directorate.main_battle_tank" + suffix)).Payload);

            foreach (var (family, wheels) in new[] { ("scout_vehicle", 6), ("patrol_vehicle", 4), ("self_propelled_artillery", 10), ("infantry_fighting_vehicle", 12), ("flak_tank", 10), ("air_defence_launcher", 6), ("cargo_truck", 8), ("supply_truck", 8), ("troop_truck", 8), ("armoured_carrier", 8), ("missile_carrier", 4), ("recon_drone", 0), ("attack_drone", 0), ("jamming_vehicle", 6), ("light_tank", 10), ("assault_tank", 16) })
            {
                string id = "unit.directorate." + family;
                RuntimeMeshData Read(string suffix) => RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse(id + suffix)).Payload);
                RuntimeMeshData hull = Read("");
                RuntimeMeshData[] lods = [Read(".lod1"), Read(".lod2")];
                int highIndices = hull.Indices.Count;
                if (family is "scout_vehicle" or "patrol_vehicle" or "self_propelled_artillery" or "infantry_fighting_vehicle" or "flak_tank" or "armoured_carrier" or "missile_carrier" or "light_tank" or "assault_tank")
                {
                    RuntimeMeshData turret = Read(".turret");
                    highIndices += turret.Indices.Count;
                    var muzzle = Assert.Single(catalog.Get(AssetId.Parse(id)).Sockets, x => x.Name == "weapon_muzzle");
                    (float sx, float sy, float outer) = family switch
                    {
                        "scout_vehicle" => (3, 2.4f, .048f),
                        "patrol_vehicle" => (2.4f, 2, .042f),
                        "armoured_carrier" => (3.2f, 2.7f, .06f),
                        "missile_carrier" => (2.6f, 2.2f, .042f),
                        "light_tank" => (3, 2.5f, .1f),
                        "assault_tank" => (4, 3.4f, .2f),
                        "infantry_fighting_vehicle" => (3.6f, 2.9f, .078f),
                        "flak_tank" => (3.6f, 3.2f, .085f),
                        _ => (3.8f, 3.2f, .16f)
                    };
                    var front = turret.Vertices.Where(v => v.Z > muzzle.Z - .0001f).ToArray();
                    Assert.NotEmpty(front);
                    Assert.All(front, v => Assert.InRange(MathF.Sqrt((MathF.Abs(v.X) - MathF.Abs(muzzle.X)) * sx * (MathF.Abs(v.X) - MathF.Abs(muzzle.X)) * sx +
                        (v.Y - muzzle.Y) * sy * (v.Y - muzzle.Y) * sy), outer * .45f, outer + .0001f));
                    Assert.Contains(catalog.Get(AssetId.Parse(id + ".turret")).MechanicalParts, p => p.Motion == MechanicalMotionKind.Cannon);
                    if (family == "missile_carrier")
                    {
                        MechanicalMeshPart[] parts = [.. catalog.Get(AssetId.Parse(id + ".turret")).MechanicalParts];
                        MechanicalMeshPart[] missiles = [.. parts.Where(p => p.Motion == MechanicalMotionKind.Missile)];
                        Assert.Equal([1f, 2, 3, 4], missiles.Select(p => p.Rate).Order());
                        // They rise together with their rails.
                        Assert.All(missiles, p => Assert.Equal(MechanicalMotionKind.Cannon, parts[p.Parent].Motion));
                    }
                }
                if (family == "air_defence_launcher")
                {
                    // Six square tubes that end where the missiles leave, and an antenna that turns by itself.
                    RuntimeMeshData launcher = Read(".turret");
                    highIndices += launcher.Indices.Count;
                    var muzzle = Assert.Single(catalog.Get(AssetId.Parse(id)).Sockets, x => x.Name == "weapon_muzzle");
                    Assert.InRange(muzzle.Z - launcher.Vertices.Max(v => v.Z), 0, .01f);
                    Assert.InRange(muzzle.Y, launcher.Vertices.Min(v => v.Y), launcher.Vertices.Max(v => v.Y));
                    Assert.Contains(catalog.Get(AssetId.Parse(id + ".turret")).MechanicalParts, p => p.Motion == MechanicalMotionKind.Cannon);
                    Assert.Contains(catalog.Get(AssetId.Parse(id)).MechanicalParts, p => p.Motion == MechanicalMotionKind.Radar);
                }
                Assert.True(highIndices > lods[0].Indices.Count && lods[0].Indices.Count > lods[1].Indices.Count);
                var record = catalog.Get(AssetId.Parse(id));
                Assert.Equal(wheels, record.MechanicalParts.Count(p => p.Motion == MechanicalMotionKind.Wheel));
                using var kit = JsonDocument.Parse(File.ReadAllText(Path.Combine(repositoryRoot,
                    "assets/source/units/directorate/authoring", family + ".kit.json")));
                float ground = -kit.RootElement.GetProperty("heightOffsetMeters").GetSingle() /
                    kit.RootElement.GetProperty("gameScaleMeters")[1].GetSingle();
                Assert.Equal(ground, hull.Vertices.Min(v => v.Y), precision: 5);
                if (family is "recon_drone" or "attack_drone") Assert.Equal(4, record.MechanicalParts.Count(p => p.Motion == MechanicalMotionKind.Fan));
                foreach (var part in record.MechanicalParts.Where(p => p.Motion == MechanicalMotionKind.Wheel))
                {
                    var pivot = Assert.Single(record.Sockets, s => s.Name == part.Socket);
                    var vertices = hull.Indices.Skip(part.FirstIndex).Take(part.IndexCount).Select(i => hull.Vertices[(int)i]).ToArray();
                    Assert.InRange(pivot.X, vertices.Min(v => v.X), vertices.Max(v => v.X));
                    Assert.InRange(pivot.Y, vertices.Min(v => v.Y), vertices.Max(v => v.Y));
                    Assert.InRange(pivot.Z, vertices.Min(v => v.Z), vertices.Max(v => v.Z));
                }
                foreach (var mesh in new[] { hull, lods[0], lods[1], Read(".damaged"), Read(".critical"), Read(".wreck") })
                {
                    Assert.True(mesh.HasNormals && mesh.HasUv0 && mesh.HasTangents);
                    Assert.Single(mesh.Sections);
                    Assert.Equal("material.directorate.unit." + family, Assert.Single(mesh.MaterialIds));
                }
                // The shell of a vehicle still carries its weapon, so it is compared with the form that does as well.
                Assert.True(Read(".wreck").Vertices.Max(v => v.Y) < lods[0].Vertices.Max(v => v.Y) + .1f);
                Assert.Empty(catalog.Get(AssetId.Parse(id + ".lod1")).MechanicalParts);
                Assert.Empty(catalog.Get(AssetId.Parse(id + ".lod2")).MechanicalParts);
            }

            foreach (UnitAssetExpectation unit in Units)
            {
                string primaryId =
                    $"unit.directorate.{unit.Name}";
                RuntimeAssetRecord primary =
                    catalog.Get(
                        AssetId.Parse(
                            primaryId));

                Assert.Equal(
                    RuntimeAssetType.Mesh,
                    primary.Type);
                Assert.Equal(
                    $"{primaryId}.collision",
                    primary.CollisionReference);
                Assert.Contains(
                    primary.Lods,
                    lod =>
                        lod.Level == 1 &&
                        lod.AssetId ==
                        $"{primaryId}.lod1");
                Assert.Contains(
                    primary.Lods,
                    lod =>
                        lod.Level == 2 &&
                        lod.AssetId ==
                        $"{primaryId}.lod2");

                foreach (string requiredSocket in
                         unit.RequiredSockets)
                {
                    Assert.Contains(
                        primary.Sockets,
                        socket =>
                            socket.Name ==
                            requiredSocket);
                }

                Assert.True(
                    catalog.Contains(
                        AssetId.Parse(
                            $"{primaryId}.lod1")));
                Assert.True(
                    catalog.Contains(
                        AssetId.Parse(
                            $"{primaryId}.lod2")));
                Assert.True(
                    catalog.Contains(
                        AssetId.Parse(
                            $"{primaryId}.collision")));
                Assert.True(
                    catalog.Contains(
                        AssetId.Parse(
                            $"material.directorate.unit.{unit.Name}")));
                Assert.True(
                    catalog.Contains(
                        AssetId.Parse(
                            $"material.directorate.symbol.{unit.Name}")));
            }
        }
        finally
        {
            if (Directory.Exists(
                    runtimeRoot))
            {
                Directory.Delete(
                    runtimeRoot,
                    recursive: true);
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory =
            new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(
                    Path.Combine(
                        directory.FullName,
                        "ForgeLine.sln")))
            {
                return directory.FullName;
            }

            directory =
                directory.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate the repository root from the test host.");
    }

    private sealed record UnitAssetExpectation(
        string Name,
        string[] RequiredSockets);
}
