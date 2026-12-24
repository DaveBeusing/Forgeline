namespace ForgeLine.Game;

/// <summary>Time of day and weather that the player chose for a match. It only changes the picture, never sight or combat.</summary>
public enum MatchDaylight : byte
{
    ClearDay = 0,
    Overcast = 1,
    Dusk = 2,
    Night = 3
}
