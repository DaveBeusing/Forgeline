using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation.Vehicles;

/// <summary>
/// Eight vehicles in the middle of a movement. In the back: a tank that brakes, a truck in a turn, a gun that has just fired,
/// a scout in a crater. In front: a tank that fires to the side, a tank on the edge of a crater, a calm truck, a gun that turns.
/// </summary>
internal static class VehicleReferenceScene
{
    private const double Step = .05;
    private const float Facing = 2.5f;
    private const int Ticks = 100, Capture = Ticks - 1;
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

    /// <param name="Speed">Metres per second at the time in seconds before the picture.</param>
    /// <param name="Turn">Radians per second to the left.</param>
    private sealed record Situation(UnitId Unit, Func<double, double> Speed, Func<double, double> Turn, float AimYaw = 0, double ShotBefore = -1, bool Deployed = false, bool Calm = false, float CraterAhead = float.NaN);

    private static readonly Situation[] Situations =
    [
        new(UnitIds.MainBattleTank, static before => before > .35 ? 8 : 8 - (.35 - before) * 22, static _ => 0),
        new(UnitIds.CargoTruck, static _ => 9, static _ => .95),
        new(UnitIds.MobileArtillery, static _ => 0, static _ => 0, ShotBefore: .2, Deployed: true),
        new(UnitIds.ScoutVehicle, static _ => 5, static _ => 0, CraterAhead: 1.9f),
        new(UnitIds.MainBattleTank, static _ => 0, static _ => 0, AimYaw: 1.35f, ShotBefore: .2),
        new(UnitIds.MainBattleTank, static _ => 3, static _ => 0, CraterAhead: 2.6f),
        new(UnitIds.SupplyTruck, static _ => 0, static _ => 0, Calm: true),
        new(UnitIds.MobileArtillery, static _ => 2.5, static _ => .7)
    ];

    internal static VisualReferenceScene Create(TerrainWorld terrain)
    {
        Vector2 target = new(650, 520);
        var marks = new GroundMarkField();
        var places = new Vector2[Situations.Length];
        for (int i = 0; i < Situations.Length; i++)
        {
            places[i] = target + new Vector2((i % 4 - 1.5f) * -9.5f, i < 4 ? 7 : -4.5f);
            if (!float.IsFinite(Situations[i].CraterAhead)) continue;
            (float sine, float cosine) = MathF.SinCos(Facing);
            var offset = new Vector2(1.1f, Situations[i].CraterAhead);
            offset = new(offset.X * cosine + offset.Y * sine, offset.Y * cosine - offset.X * sine);
            marks.Add(new(GroundMarkKind.Crater, At(places[i] + offset), Vector3.UnitY, 4.5f, .95f));
        }
        var ground = new VehicleGround(terrain, marks, null);
        var catalog = DirectorateContent.CreateUnitCatalog();
        var instances = new List<RenderInstance>();
        for (int i = 0; i < Situations.Length; i++)
        {
            Situation now = Situations[i];
            if (!VehicleTraits.TryGet(now.Unit, out VehicleTraits traits)) throw new InvalidOperationException("The unit is not a vehicle.");
            Vector3 size = catalog[now.Unit].VisualScale;
            var entity = new EntityId((uint)i + 1, 1);
            // The way is known before the ground, so that it ends at the place of the vehicle.
            var way = new (Vector2 Place, double Yaw)[Ticks];
            double yaw = 0;
            Vector2 at = default;
            for (int tick = 0; tick < Ticks; tick++)
            {
                double before = (Capture - tick) * Step;
                yaw += now.Turn(before) * Step;
                at += new Vector2((float)Math.Sin(yaw), (float)Math.Cos(yaw)) * (float)(Math.Max(0, now.Speed(before)) * Step);
                way[tick] = (at, yaw);
            }
            // All of them end up in the same direction.
            double turn = Facing - yaw;
            var history = new MechanicalPoseHistory();
            MechanicalPose pose = default;
            Vector3 middle = default;
            Quaternion rotation = default;
            for (int tick = 0; tick < Ticks; tick++)
            {
                Vector2 rest = way[tick].Place - at;
                (float sine, float cosine) = MathF.SinCos((float)turn);
                middle = At(places[i] + new Vector2(rest.X * cosine + rest.Y * sine, rest.Y * cosine - rest.X * sine)) + new Vector3(0, traits.Lift, 0);
                rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(way[tick].Yaw + turn));
                history.Begin(new(1), (ulong)tick, Step);
                bool shot = now.ShotBefore >= 0 && tick == Capture - (int)Math.Round(now.ShotBefore / Step);
                pose = history.Capture(entity, middle, rotation, true, shot, now.Unit == UnitIds.MobileArtillery && now.Deployed ? .45f : 0, false,
                    vehicle: new(ground, traits, size, now.AimYaw, false, now.Deployed, !now.Calm));
            }
            instances.Add(new(entity, new(middle, rotation, size), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
                Selectable: new(i % 2 == 0 ? VisualReferenceScene.OwnSide : VisualReferenceScene.OtherSide, ControllableEntityCategory.None),
                UnitFeature: new(now.Unit, UnitPresentationDamageState.Intact, now.AimYaw), MechanicalPose: pose));
        }
        var snapshot = new PresentationSnapshot(new SimulationTick(VisualReferenceScene.FixedTick), TimeSpan.FromMilliseconds(50), 0, [.. instances]) { GroundMarks = marks.Capture() };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { kind = VisualReferenceSceneKind.VehicleMotion, version = 1, instances }, Options)));
        return new(VisualReferenceSceneKind.VehicleMotion, At(target), snapshot, default, fingerprint);

        Vector3 At(Vector2 place) => terrain.TrySampleHeight(place.X, place.Y, out float height)
            ? new(place.X, height, place.Y) : throw new InvalidOperationException("The vehicles stand outside the terrain.");
    }
}
