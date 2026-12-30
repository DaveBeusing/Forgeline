using System.Globalization;
using System.Resources;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>The reasons for not firing in the language of the player.</summary>
public static class FireObstacleText
{
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.FireObstacleText", typeof(FireObstacleText).Assembly);

    public static string Name(FireObstacle obstacle) => obstacle == FireObstacle.None ? "" : Text(obstacle.ToString());

    /// <summary>The reason and what helps.</summary>
    /// <param name="closing">The unit is already on its way to a better place.</param>
    public static string Get(FireReport report, bool closing = false) => report.Obstacle == FireObstacle.None ? "" : Name(report.Obstacle) + " / " + Hint(report, closing);

    /// <summary>The same for some units of a group, such as "3 OF 8: NO LINE OF FIRE".</summary>
    public static string Get(FireReport report, int affected, int armed, bool closing = false) => report.Obstacle == FireObstacle.None ? ""
        : armed <= 1 ? Get(report, closing) : Text("Group").Replace("{0}", Number(affected), StringComparison.Ordinal).Replace("{1}", Number(armed), StringComparison.Ordinal)
            .Replace("{2}", Get(report, closing), StringComparison.Ordinal);

    /// <summary>Why the last guided missile missed. Nothing if it hit or if nobody is left who could tell.</summary>
    public static string Of(MissileLoss loss) => loss is MissileLoss.None or MissileLoss.ShooterGone ? "" : Text("MissileLost") + " / " + Text("Missile" + loss);

    /// <summary>One sign for the mark above a unit.</summary>
    public static string Symbol(FireObstacle obstacle) => obstacle switch
    {
        FireObstacle.None => "",
        FireObstacle.NotIdentified => "?",
        FireObstacle.NoAmmunition => "!",
        FireObstacle.Pinned => "P",
        FireObstacle.OutOfRange => "R",
        FireObstacle.HoldsFire => "H",
        _ => "X"
    };

    private static string Hint(FireReport report, bool closing) => closing && report.Obstacle is (FireObstacle.OutOfRange or FireObstacle.NoLineOfFire) ? Text("Closing")
        // Rounded up to five metres, so that the number does not flicker and is always enough.
        : Text(report.Obstacle + "Hint").Replace("{0}", Number(Math.Max(5, (int)MathF.Ceiling(report.Meters / 5) * 5)), StringComparison.Ordinal);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;
}
