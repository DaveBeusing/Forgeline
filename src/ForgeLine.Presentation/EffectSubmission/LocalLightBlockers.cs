using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Core;
using ForgeLine.Simulation;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>
/// Finds the vehicles, buildings and houses that stand around the few lights with a shadow. It only reads the visible
/// snapshot, so a shadow cannot give away what the player does not see.
/// </summary>
internal sealed class LocalLightBlockers
{
    private const float MinimumHeightMeters = 1;
    /// <summary>A box this close around a light would swallow it, like the wreck around its own fire.</summary>
    private const float ClearanceMeters = .5f;
    private readonly int[] _lights = new int[GraphicsLocalLightSettings.MaximumShadows];
    private readonly float[] _strengths = new float[GraphicsLocalLightSettings.MaximumShadows];
    private readonly int[] _counts = new int[GraphicsLocalLightSettings.MaximumShadows];
    private readonly GraphicsLightBlocker[] _boxes = new GraphicsLightBlocker[GraphicsLocalLightSettings.MaximumShadows * GraphicsLocalLightFrame.BlockersPerLight];
    private readonly float[] _distances = new float[GraphicsLocalLightSettings.MaximumShadows * GraphicsLocalLightFrame.BlockersPerLight];
    private ChunkDecorationSnapshot? _scenery;
    private GraphicsLightBlocker[] _houses = [];
    private int[] _housePlaces = [];
    private FactionId? _houseFaction;
    private ulong _houseRevision;
    private SimulationSessionId _houseSession;
    private int _count;

    /// <summary>Asks for a shadow of a light in the frame that is prepared next.</summary>
    internal void Add(int light, float strength)
    {
        if (_count == _lights.Length) throw new InvalidOperationException("The limit of lights with shadows is reached.");
        _lights[_count] = light;
        _strengths[_count++] = strength;
    }

    internal void Prepare(RenderWorld world, PresentationSnapshot snapshot, float alpha, GraphicsLocalLightFrame frame)
    {
        if (_count == 0) return;
        ReadScenery(snapshot.ChunkDecorations, snapshot.SettlementDamage, snapshot.SessionId);
        Array.Clear(_counts);
        for (int i = 0; i < world.InstanceCount; i++)
        {
            ref readonly InstanceCore core = ref snapshot.GetCore(i);
            if ((core.Visibility & RenderVisibilityMask.World) == 0 || !MayBlock(core) || !IsNear(frame, core.Transform.Position, core.Transform.Scale.Length())) continue;
            RenderInstance instance = world.GetInterpolatedInstance(i, alpha);
            if (instance.BuildingFeature.IsDestroyed) continue;
            Vector3 side = Vector3.Transform(Vector3.UnitX, instance.Transform.Rotation);
            Offer(frame, Box(instance.Transform.Position, PresentationBounds.ResolveLocalHalfExtents(instance), new(side.X, side.Z)));
        }
        foreach (ref readonly GraphicsLightBlocker house in _houses.AsSpan()) Offer(frame, house);
        for (int i = 0; i < _count; i++)
            if (_counts[i] > 0) frame.AddShadow(_lights[i], _strengths[i], _boxes.AsSpan(i * GraphicsLocalLightFrame.BlockersPerLight, _counts[i]));
        _count = 0;
    }

    private static bool MayBlock(in InstanceCore core) => core.Features.Building.IsSpecified ||
        core.Features.Unit.IsSpecified && core.Motion?.IsInfantry != true;

    private static GraphicsLightBlocker Box(Vector3 center, Vector3 half, Vector2 side) =>
        new(center, half.Y, side.LengthSquared() > 1e-6f ? Vector2.Normalize(side) : Vector2.UnitX, new(half.X, half.Z));

    /// <summary>A rough check with room for the way that a vehicle moves between two ticks.</summary>
    private bool IsNear(GraphicsLocalLightFrame frame, Vector3 center, float size)
    {
        for (int i = 0; i < _count; i++)
        {
            ref readonly GraphicsLocalLight light = ref frame.Lights[_lights[i]];
            float reach = light.Radius + size + 5;
            if (Vector3.DistanceSquared(light.Position, center) < reach * reach) return true;
        }
        return false;
    }

    /// <summary>Each light keeps the nearest boxes. Those shade the largest part of its ground.</summary>
    private void Offer(GraphicsLocalLightFrame frame, in GraphicsLightBlocker box)
    {
        if (box.HalfHeight * 2 < MinimumHeightMeters) return;
        for (int i = 0; i < _count; i++)
        {
            ref readonly GraphicsLocalLight light = ref frame.Lights[_lights[i]];
            Vector3 offset = light.Position - box.Center;
            float reach = light.Radius + box.HalfHeight + box.HalfSides.X + box.HalfSides.Y;
            if (offset.LengthSquared() >= reach * reach) continue;
            // The second side is the first one turned by a quarter, as in the shader.
            var inside = new Vector3(offset.X * box.Side.X + offset.Z * box.Side.Y, offset.Y, offset.Z * box.Side.X - offset.X * box.Side.Y);
            Vector3 outside = Vector3.Max(Vector3.Abs(inside) - new Vector3(box.HalfSides.X, box.HalfHeight, box.HalfSides.Y), Vector3.Zero);
            float distance = outside.Length();
            if (distance < ClearanceMeters || distance >= light.Radius) continue;
            int first = i * GraphicsLocalLightFrame.BlockersPerLight, place = first + _counts[i];
            if (_counts[i] == GraphicsLocalLightFrame.BlockersPerLight)
            {
                if (_distances[place - 1] <= distance) continue;
                place--;
            }
            else _counts[i]++;
            for (; place > first && _distances[place - 1] > distance; place--) (_distances[place], _boxes[place]) = (_distances[place - 1], _boxes[place - 1]);
            (_distances[place], _boxes[place]) = (distance, box);
        }
    }

    private void ReadScenery(ChunkDecorationSnapshot? scenery, SettlementBuildingKnowledgeSnapshot? knowledge, SimulationSessionId session)
    {
        bool fresh = !ReferenceEquals(scenery, _scenery) || knowledge?.Faction != _houseFaction || session != _houseSession ||
            (knowledge?.Revision ?? 0) < _houseRevision;
        if (!fresh && (knowledge?.Revision ?? 0) == _houseRevision) return;
        _scenery = scenery; _houseFaction = knowledge?.Faction; _houseRevision = knowledge?.Revision ?? 0; _houseSession = session;
        if (fresh)
        {
            _housePlaces = scenery is null ? [] : Enumerable.Repeat(-1, scenery.Settlement.Objects.Count).ToArray();
            var houses = new List<GraphicsLightBlocker>();
            for (int index = 0; index < _housePlaces.Length; index++)
            {
                SettlementObject item = scenery!.Settlement.Objects[index];
                if (SettlementCatalog.Models[item.Model].Role != SettlementRole.Building) continue;
                _housePlaces[index] = houses.Count; houses.Add(House(item, SettlementBuildingStage.Intact));
            }
            _houses = [.. houses];
        }
        if (knowledge is null || scenery is null) return;
        foreach (KnownSettlementBuilding building in knowledge.Buildings)
        {
            if ((uint)building.ObjectIndex >= _housePlaces.Length || _housePlaces[building.ObjectIndex] < 0) continue;
            _houses[_housePlaces[building.ObjectIndex]] = House(scenery.Settlement.Objects[building.ObjectIndex], building.Stage);
        }
    }

    internal static GraphicsLightBlocker House(SettlementObject house, SettlementBuildingStage stage)
    {
        SettlementModel model = SettlementCatalog.Models[house.Model];
        Vector3 half = new Vector3(model.Width, model.Height, model.Depth) * (house.ScalePermille / 2_000_000f);
        if (stage == SettlementBuildingStage.Rubble)
        {
            if (half.Y * 2 < 18) return default;
            half *= .4f;
        }
        (float sine, float cosine) = MathF.SinCos(house.YawCentidegrees * MathF.PI / 18_000);
        // The model stands on its lowest point.
        return new(new Vector3(house.X, house.Y, house.Z) / 1000 + Vector3.UnitY * half.Y, half.Y, new(cosine, -sine), new(half.X, half.Z));
    }
}
