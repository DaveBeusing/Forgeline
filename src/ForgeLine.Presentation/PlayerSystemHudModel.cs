using ForgeLine.Game;

namespace ForgeLine.Presentation;

internal static class PlayerSystemHudModel
{
    public const string OnboardingHint =
        "HOME BASE  ESC CONTROLS  SPACE PAUSE  SHIFT+F12 GUIDE";

    public const string PlanningPauseHint = "SPACE RESUME  ESC MENU";

    public static string ResolveMatchResultLabel(
        PlayerMatchStatus status) =>
        status switch
        {
            PlayerMatchStatus.Victory =>
                "VICTORY",
            PlayerMatchStatus.Defeat =>
                "DEFEAT",
            PlayerMatchStatus.Draw =>
                "DRAW",
            _ =>
                "MATCH COMPLETE"
        };
}
