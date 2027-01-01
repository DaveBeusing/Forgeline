using System.Numerics;

namespace ForgeLine.Presentation;

/// <summary>A square sign. A start carries the number of its player. The position is given in parts of both map sides and the size in parts of the width.</summary>
public readonly record struct MapPreviewMark(Vector2 Position, float Size, Vector4 Color, string Label = "");

/// <summary>The sheet of a map before the match, with the signs that lie on it and the numbers that describe the place.</summary>
public sealed record MapPreviewPicture(MapChart Chart, float WidthMeters, float DepthMeters, IReadOnlyList<MapPreviewMark> Marks, int Crossings, int Buildings, int Deposits,
    string? BiomeProfileId = null)
{
    /// <summary>The share of a real place that is city. Null for every other map.</summary>
    public float? CityShare { get; init; }
}

/// <summary>The place for the picture of a map, with or without a picture.</summary>
public readonly record struct MapPreviewView(MapPreviewPicture? Picture, string Hint, IReadOnlyList<(string Name, Vector4 Color)> Legend);

/// <summary>One line of a panel that only informs. A line without a label is a text over the whole width.</summary>
public readonly record struct FrontendPanelLineView(string Label, string Value, bool IsWarning = false);

/// <summary>A panel beside the rows of a page. It never takes input.</summary>
public sealed record FrontendPanelView(string Code, string Title, IReadOnlyList<FrontendPanelLineView> Lines, MapPreviewView? Map = null);
