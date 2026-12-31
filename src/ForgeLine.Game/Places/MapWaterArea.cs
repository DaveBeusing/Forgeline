namespace ForgeLine.Game;

/// <summary>The surface of a water in a real place: a river, the basin of a harbour or a pond. Points are x, z, x, z in decimeters.</summary>
/// <param name="Flows">Whether it is part of a river. The nearest <see cref="MapRiver"/> says how fast.</param>
public sealed record MapWaterArea(string Key, float LevelMeters, bool Flows, int[] Outline, int[][] Holes);
