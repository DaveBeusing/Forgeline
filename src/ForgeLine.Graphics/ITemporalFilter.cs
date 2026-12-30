using System.Numerics;

namespace ForgeLine.Graphics;

/// <summary>What a temporal filter gets besides the pictures: the camera now and before, and the sizes.</summary>
/// <param name="WorldSize">Size of the drawn world in pixels.</param>
/// <param name="Size">Size of the finished picture in pixels.</param>
/// <param name="Shift">Part of a pixel by which this frame was moved.</param>
/// <param name="Blended">Number of earlier frames that the filter should count.</param>
/// <param name="StartsOver">Earlier frames show something else and have to be forgotten.</param>
internal readonly record struct TemporalPicture(GraphicsTemporalView View, GraphicsTemporalView Earlier, Vector2 WorldSize, Vector2 Size,
    Vector2 Shift, int Blended, bool StartsOver);

/// <summary>
/// Makes a picture of full size from the world of this frame and what it kept of earlier ones. Everything around it, from
/// moving the world by parts of a pixel to interface and particles, stays the same for another filter.
/// </summary>
internal interface ITemporalFilter
{
    /// <summary>Records the filter and returns the shader-readable view of the finished picture.</summary>
    int Record(in TemporalPicture picture);

    /// <summary>The recorded picture belongs to the history. Frames that must leave no trace do not call this.</summary>
    void Keep();
}
