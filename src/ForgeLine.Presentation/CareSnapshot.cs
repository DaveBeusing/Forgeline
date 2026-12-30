using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum CareKind : byte { OnTheWay, UnderFire, NewSoldiers, Treatment, NoMaterial }

/// <summary>An own squad that is treated or that waits for new soldiers.</summary>
public readonly record struct CareView(EntityId Squad, Vector3 Position, float Height, CareKind Kind, int Standing, int Full);

/// <summary>The own squads that recover, for a badge above each of them.</summary>
public sealed record CareSnapshot(IReadOnlyList<CareView> Squads)
{
    private static readonly Vector4 Color = new(.45f, .92f, .68f, .95f), WaitingColor = new(.95f, .8f, .4f, .95f);
    public static CareSnapshot Empty { get; } = new([]);

    internal static CareSnapshot Capture(EntityRegistry entities, PlayerId player, IReadOnlyList<EntityId> selected)
    {
        if (entities.GetComponentCount<ReinforceOrder>() + entities.GetComponentCount<RepairRecoveryState>() == 0) return Empty;
        List<CareView>? squads = null;
        foreach (EntityId squad in entities.Query<SuppressionProfile, UnitIdentity>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.TryGetComponent(squad, out ControllableEntity control) || control.Owner != player ||
                !entities.TryGetComponent(squad, out HealthState health) || health.IsDepleted) continue;
            bool ordered = entities.HasComponent<ReinforceOrder>(squad), recovers = entities.TryGetComponent(squad, out RepairRecoveryState state);
            // The free treatment needs no attention unless the player looks at the squad.
            if (!ordered && !(recovers && (state.ResourceConsumedThisTick > 0 || selected.Contains(squad)))) continue;
            CareKind kind = !FieldMedicineRules.IsCalm(entities, squad) ? CareKind.UnderFire : !recovers ? CareKind.OnTheWay :
                state.Status == RepairRecoveryStatus.NoMaterial ? CareKind.NoMaterial : state.ResourceConsumedThisTick > 0 || !ordered && !entities.HasComponent<TreatmentProvider>(state.Provider) ? CareKind.NewSoldiers : CareKind.Treatment;
            int full = FieldMedicineRules.SoldiersOf(entities.GetComponent<UnitIdentity>(squad).UnitId);
            WorldTransform pose = entities.GetComponent<WorldTransform>(squad);
            (squads ??= []).Add(new(squad, pose.Position, MathF.Abs(pose.Scale.Y), kind, Math.Clamp((int)Math.Ceiling(health.Current / health.Maximum * full - 1e-6), 1, full), full));
        }
        return squads is null ? Empty : new(squads);
    }

    public void Draw(DebugDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (CareView item in Squads)
            draw.Label(item.Position + Vector3.UnitY * (item.Height * .5f + 1), CareText.Of(item), item.Kind is CareKind.UnderFire or CareKind.NoMaterial ? WaitingColor : Color);
    }
}

/// <summary>What the player reads about squads that recover.</summary>
public static class CareText
{
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.CareText", typeof(CareText).Assembly);

    public static string Of(in CareView view) => string.Format(CultureInfo.InvariantCulture, Resources.GetString(view.Kind.ToString(), CultureInfo.CurrentUICulture) ?? view.Kind.ToString(), view.Standing, view.Full);
}
