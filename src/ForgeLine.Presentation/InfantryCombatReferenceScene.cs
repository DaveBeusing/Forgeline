using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation.Squads;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Eight squads that show how soldiers fight and fall. In the back: against infantry, against a vehicle, reloading, engineers.
/// In front: setting off, hit by bullets from the left, in the middle of an explosion, and what is left of it.
/// </summary>
internal static class InfantryCombatReferenceScene
{
    private const double Step = .05;
    private const int Ticks = 60;
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

    internal static VisualReferenceScene Create(TerrainWorld terrain)
    {
        const float middle = .9f;
        Vector2 target = new(650, 520);
        var ground = new SquadSurroundings(terrain, [], []);
        var instances = new List<RenderInstance>();
        InfantryActionInput waits = new(true, false, false, false, false, 0, false, InfantryPosture.Standing), aims = waits with { Aiming = true };
        for (int i = 0; i < 8; i++)
        {
            bool engineers = i == 3;
            var place = target + new Vector2((i % 4 - 1.5f) * -8.5f + 3, i < 4 ? 7 : -3);
            Vector3 feet = At(place);
            SquadSoldiers? soldiers = null;
            for (int tick = 0; tick < Ticks; tick++)
            {
                bool now = tick >= Ticks - 8;
                InfantryActionInput input = i < 4 ? aims with { Reloading = i == 2 && now, ReloadRemainingSeconds = .7 } : waits;
                // The fifth squad has just begun to march.
                float walked = i == 4 ? MathF.Max(0, tick - Ticks + 12) * .08f : 0;
                Vector3 before = At(place + new Vector2(0, MathF.Max(0, walked - .08f))), after = At(place + new Vector2(0, walked));
                soldiers = SquadMovement.Advance(soldiers, before, Quaternion.Identity,
                    new(after, Quaternion.Identity, new(after.X - before.X, after.Z - before.Z), tick * Step, soldiers is null ? 0 : Step, SquadSoldiers.Count, (uint)i + 5, input,
                        i is 0 or 3 && tick == Ticks - 1 ? .06 : -1) { HasSupport = !engineers, AimsAtArmor = i == 1 }, ground);
                feet = after;
            }
            var action = new InfantryAnimationPose(true, InfantryAction.Idle, 0, true);
            if (i > 4)
            {
                SquadHit hit = i == 5 ? new(HitForce.Bullet, new(-1, 0)) : new(HitForce.Blast, place + new Vector2(.4f, .3f));
                action = new(true, InfantryAction.Death, i == 5 ? .45 : i == 6 ? .3 : 1, false);
                soldiers = SquadMovement.Lying(SquadMovement.Fall(soldiers!, hit, feet, Quaternion.Identity, ground), action.Phase, 0);
            }
            instances.Add(new(new EntityId((uint)i + 1, 1), new(feet + new Vector3(0, middle, 0), Quaternion.Identity, new(middle * 2)), new(1),
                RenderMaterialHandle.Default, RenderVisibilityMask.World,
                Selectable: new(i % 2 == 0 ? VisualReferenceScene.OwnSide : VisualReferenceScene.OtherSide, ControllableEntityCategory.None),
                UnitFeature: new(engineers ? UnitIds.CombatEngineer : UnitIds.RifleSquad, UnitPresentationDamageState.Intact),
                MechanicalPose: new MechanicalPose(true, 0, 0, Ticks * Step, -1, 0, 0) { Infantry = action with { Soldiers = soldiers } }));
        }
        var snapshot = new PresentationSnapshot(new SimulationTick(VisualReferenceScene.FixedTick), TimeSpan.FromMilliseconds(50), 0, [.. instances]);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { kind = VisualReferenceSceneKind.InfantryCombat, version = 1, instances }, Options)));
        return new(VisualReferenceSceneKind.InfantryCombat, At(target), snapshot, default, fingerprint);

        Vector3 At(Vector2 place) => terrain.TrySampleHeight(place.X, place.Y, out float height)
            ? new(place.X, height, place.Y) : throw new InvalidOperationException("The squads stand outside the terrain.");
    }
}
