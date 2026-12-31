using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal readonly record struct AimLine(string Caption, string Value, CrewLevel Level = CrewLevel.Calm);

/// <summary>The words beside the pointer while the player aims at an enemy or plans a fire mission.</summary>
/// <param name="Note">A sentence over the whole width at the end.</param>
/// <param name="Effect">Filled marks from 0 to 3 beside the effect, or nothing for a fire mission.</param>
internal sealed record AimReadout(RtsUiIcon Symbol, string Title, IReadOnlyList<AimLine> Lines, string Note, CrewLevel NoteLevel, int? Effect)
{
    /// <summary>The enemy that the readout tells about. The usual words about it are left out then.</summary>
    internal static EntityId Target(PresentationSnapshot snapshot, in HoverTooltipView hover, in TacticalTargetingView targeting) =>
        snapshot.Hover is { Category: PlayerHoverCategory.IdentifiedContact } enemy && enemy.Tick == snapshot.Tick && enemy.SessionId == snapshot.SessionId &&
        snapshot.FireStatus is { Armed: > 0 } fire && fire.HoverTarget == enemy.Entity &&
        (targeting.AttackTarget == enemy.Entity || targeting.Mode == TacticalTargetingMode.None && hover.Ready && hover.Entity == enemy.Entity) ? enemy.Entity : EntityId.Invalid;

    internal static AimReadout? OfTarget(PresentationSnapshot snapshot, EntityId target)
    {
        if (!target.IsValid || snapshot.Hover is not { } enemy || enemy.Entity != target || snapshot.FireStatus is not { } fire) return null;
        AimForecast? forecast = snapshot.Aim?.Forecast is { } known && known.Target == target ? known : null;
        var lines = new List<AimLine>(5);
        if (forecast is not null)
        {
            lines.Add(new(HudText.Get("Aim.Distance"), Distance(forecast.DistanceMeters)));
            lines.Add(new(HudText.Get("Aim.Side"), HudText.Get(forecast.Zone switch
            {
                ArmorZone.Front => "Aim.Front",
                ArmorZone.Side => "Aim.Flank",
                ArmorZone.Rear => "Aim.Rear",
                ArmorZone.Top => "Aim.Top",
                _ => "Aim.NoArmor"
            })));
            lines.Add(new(HudText.Get("Crew.Cover"), forecast.Protection < .995 ? $"{HudText.Get("Crew.Damage")} −{Percent(1 - forecast.Protection)}" : HudText.Get("Crew.NoCover"),
                forecast.Protection < .995 ? CrewLevel.Caution : CrewLevel.Calm));
        }
        // The line is only examined once nothing else keeps the unit from firing. The note says what does.
        (string line, CrewLevel free) = fire.HoverObstacle switch
        {
            FireObstacle.None => fire.HoverSettled ? ("Aim.Clear", CrewLevel.Ready) : ("Aim.Checking", CrewLevel.Calm),
            FireObstacle.Reloading or FireObstacle.LockingOn => ("Aim.Clear", CrewLevel.Ready),
            FireObstacle.NoLineOfFire => ("Aim.NotClear", CrewLevel.Warning),
            _ => ("Aim.NoLine", CrewLevel.Calm)
        };
        lines.Add(new(HudText.Get("Aim.LineOfFire"), HudText.Get(line), free));
        (string effect, CrewLevel level, int marks) = forecast?.Effect switch
        {
            AimEffect.Full => ("Aim.EffectFull", CrewLevel.Ready, 3),
            AimEffect.Reduced => ("Aim.EffectReduced", CrewLevel.Caution, 2),
            AimEffect.Little => ("Aim.EffectLittle", CrewLevel.Warning, 1),
            _ => ("Aim.EffectNone", CrewLevel.Warning, 0)
        };
        lines.Add(new(HudText.Get("Aim.Effect"), HudText.Get(effect), level));
        string title = HudText.Get(enemy.DisplayName);
        if (enemy.EnemyRank != UnitRank.None) title += ", " + RankText.Of(enemy.EnemyRank);
        return new(enemy.RoleIcon, title, lines, fire.Hover, fire.HoverObstacle is FireObstacle.Reloading or FireObstacle.LockingOn ? CrewLevel.Calm : CrewLevel.Warning, marks);
    }

    internal static AimReadout OfMission(in FireMissionPlan plan, in AxisAlignedBounds world)
    {
        Span<char> square = stackalloc char[8];
        int length = MapGrid.Square(square, world, plan.Target);
        var lines = new List<AimLine>(5)
        {
            new(HudText.Get("Aim.Square"), length > 0 ? square[..length].ToString() : "–"),
            new(HudText.Get("Aim.Guns"), $"{plan.GunsInRange}/{plan.Guns}", plan.GunsInRange == 0 ? CrewLevel.Warning : plan.GunsInRange < plan.Guns ? CrewLevel.Caution : CrewLevel.Calm),
            new(HudText.Get("Aim.Rounds"), plan.Rounds.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(HudText.Get("Aim.Spread"), $"± {plan.ScatterMeters:0} m"),
            new(HudText.Get("Aim.Flight"), plan.GunsInRange > 0 ? $"{plan.FlightSeconds:0} s" : "–")
        };
        // The danger to own units comes before everything else.
        (string note, CrewLevel level) = plan switch
        {
            { OwnInDanger: > 0 } => ($"{HudText.Get("Aim.Danger")}: {plan.OwnInDanger}", CrewLevel.Warning),
            { GunsInRange: 0 } => (HudText.Get(plan.TooClose ? "Aim.TooClose" : "Aim.TooFar"), CrewLevel.Warning),
            { Smoke: true } => (HudText.Get("Aim.SmokeSafe"), CrewLevel.Calm),
            _ => (HudText.Get("Aim.Safe"), CrewLevel.Ready)
        };
        return new(RtsUiIcon.SymbolArtillery, HudText.Get(plan.Smoke ? "Aim.SmokeMission" : "Aim.FireMission"), lines, note, level, null);
    }

    private static string Distance(float meters)
    {
        Span<char> text = stackalloc char[16];
        return text[..ReadoutFormat.Distance(text, meters, HudText.Language)].ToString();
    }

    private static string Percent(double share)
    {
        Span<char> text = stackalloc char[16];
        return text[..ReadoutFormat.Percent(text, share, HudText.Language)].ToString();
    }
}
