using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation.Vehicles;

/// <summary>
/// Helicopters in the middle of a movement. In the back: one that speeds up, one in a turn, one that brakes and one that
/// falls. In front: one that is parked, one that starts its rotor, one that lands and a badly damaged one that hovers.
/// The flight shows twelve of them on the same course and is the load for the budget.
/// </summary>
internal static class HelicopterReferenceScene
{
    private const double Step = .05;
    private const float Facing = 2.5f;
    private const int Ticks = 160, Capture = Ticks - 1, Flying = 12;
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

    /// <param name="Speed">Metres per second at the time in seconds before the picture.</param>
    /// <param name="Turn">Radians per second to the left.</param>
    /// <param name="Height">Metres between the wheels and the ground.</param>
    private sealed record Situation(Func<double, double> Speed, Func<double, double> Turn, Func<double, double> Height, AircraftCondition Condition = AircraftCondition.Sound, bool EngineRuns = true);

    private static readonly Situation[] Situations =
    [
        new(static before => Math.Max(0, 3 - before) * 7, static _ => 0, static _ => 11),
        new(static _ => 20, static _ => .42, static _ => 13),
        new(static before => 24 - Math.Max(0, 2 - before) * 8, static _ => 0, static _ => 10),
        new(static _ => 14, static _ => 0, static before => 9 + 4.9 * Math.Max(0, 1.4 * 1.4 - (1.4 - before) * (1.4 - before)), AircraftCondition.Falling),
        new(static _ => 0, static _ => 0, static _ => 0, EngineRuns: false),
        new(static _ => 0, static _ => 0, static _ => 0),
        new(static _ => 0, static _ => 0, static before => 3 + before * 3),
        new(static _ => 0, static _ => 0, static _ => 8, AircraftCondition.Shaky)
    ];

    internal static bool Contains(VisualReferenceSceneKind kind) => kind is VisualReferenceSceneKind.HelicopterMotion or VisualReferenceSceneKind.HelicopterFlight;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, TerrainWorld terrain)
    {
        Vector2 target = new(650, 520);
        bool flight = kind == VisualReferenceSceneKind.HelicopterFlight;
        var instances = new List<RenderInstance>();
        for (int i = 0; i < (flight ? Flying : Situations.Length); i++)
        {
            Situation now = flight ? new(static _ => 26, static _ => 0, static _ => 24) : Situations[i];
            Vector2 place = target + (flight ? new Vector2((i % 4 - 1.5f) * -21, (i / 4 - 1) * 24) : new Vector2((i % 4 - 1.5f) * -21, i < 4 ? 15 : -13));
            instances.Add(Fly(terrain, (uint)i + 1, now, place));
        }
        var snapshot = new PresentationSnapshot(new SimulationTick(VisualReferenceScene.FixedTick), TimeSpan.FromSeconds(Step), 0, [.. instances]);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, version = 1, instances }, Options)));
        return new(kind, At(terrain, target), snapshot, default, fingerprint);
    }

    private static RenderInstance Fly(TerrainWorld terrain, uint number, Situation now, Vector2 end)
    {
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
        // The way is known before the ground, so that it ends at the place of the aircraft and all of them look in the same direction.
        double turn = Facing - yaw;
        (float sine, float cosine) = MathF.SinCos((float)turn);
        var flight = new Course(terrain, number);
        for (int tick = 0; tick < Ticks; tick++)
        {
            double before = (Capture - tick) * Step;
            Vector2 rest = way[tick].Place - at;
            bool falls = now.Condition == AircraftCondition.Falling;
            flight.Advance((ulong)tick, end + new Vector2(rest.X * cosine + rest.Y * sine, rest.Y * cosine - rest.X * sine), (float)(way[tick].Yaw + turn), (float)now.Height(before),
                falls && before > 1.4 ? AircraftCondition.Sound : now.Condition, now.EngineRuns);
        }
        return flight.Show(number % 2 == 1 ? VisualReferenceScene.OwnSide : VisualReferenceScene.OtherSide);
    }

    private static Vector3 At(TerrainWorld terrain, Vector2 place) => terrain.TrySampleHeight(place.X, place.Y, out float height)
        ? new(place.X, height, place.Y) : throw new InvalidOperationException("The helicopters fly outside the terrain.");

    /// <summary>One helicopter that is moved by hand. The recorded flight uses it too.</summary>
    internal sealed class Course(TerrainWorld terrain, uint number)
    {
        internal static readonly Vector3 Size = new(14.6f, 4.8f, 17);
        private readonly MechanicalPoseHistory _history = new();
        private readonly VehicleGround _ground = new(terrain, null, null);
        private readonly EntityId _entity = new(number, 1);
        private readonly AircraftTraits _traits = UnitPresentationCatalog.Get(UnitIds.TransportHelicopter).Aircraft!.Value;
        private Vector3 _middle;
        private Quaternion _rotation;
        private MechanicalPose _pose;
        private bool _airborne;
        private AircraftCondition _condition;

        internal void Advance(ulong tick, Vector2 place, float yaw, float height, AircraftCondition condition = AircraftCondition.Sound, bool engineRuns = true)
        {
            _middle = At(terrain, place) + new Vector3(0, _traits.Lift + height, 0);
            _rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            (_airborne, _condition) = (height > .01f, condition);
            _history.Begin(new(1), tick, Step);
            _pose = _history.Capture(_entity, _middle, _rotation, true, false, 0, false, aircraft: new(_ground, _traits, Size, condition, _airborne, engineRuns));
        }

        internal RenderInstance Show(PlayerId owner) => new(_entity, new(_middle, _rotation, Size), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
            Selectable: new(owner, ControllableEntityCategory.None),
            UnitFeature: new UnitFeaturePresentationMetadata(UnitIds.TransportHelicopter, _condition switch
            {
                AircraftCondition.Falling or AircraftCondition.Wreck => UnitPresentationDamageState.Wreck,
                AircraftCondition.Shaky => UnitPresentationDamageState.Critical,
                _ => UnitPresentationDamageState.Intact
            }) { IsAirborne = _airborne && _condition < AircraftCondition.Falling }, MechanicalPose: _pose);
    }
}
