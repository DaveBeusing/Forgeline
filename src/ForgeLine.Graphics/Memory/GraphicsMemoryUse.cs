namespace ForgeLine.Graphics;

/// <summary>Shared heaps of one kind of resource and the larger resources with memory of their own.</summary>
public readonly record struct GraphicsMemoryPoolUse(int Heaps, int PlacedResources, ulong PlacedBytes, ulong HeapBytes, ulong OwnMemoryBytes)
{
    /// <summary>Memory that the pool holds, including unused places.</summary>
    public ulong HeldBytes => HeapBytes + OwnMemoryBytes;
}

/// <summary>Graphics memory that the renderer holds, by what it is for.</summary>
/// <param name="Meshes">Vertices and indices that never change.</param>
/// <param name="Textures">Textures that never change.</param>
/// <param name="FrameData">Buffers that the processor writes again and again.</param>
/// <param name="Staging">Memory through which meshes and textures reach the graphics card.</param>
/// <param name="Targets">Pictures and depth that a frame is drawn into, without the back buffers.</param>
/// <param name="Computed">Buffers and textures that compute passes write, and buffers that are read back.</param>
/// <param name="FrameDataOnCard">The processor writes frame data directly into the memory of the graphics card.</param>
public readonly record struct GraphicsMemoryUse(
    GraphicsMemoryPoolUse Meshes,
    GraphicsMemoryPoolUse Textures,
    GraphicsMemoryPoolUse FrameData,
    ulong Staging,
    ulong Targets,
    ulong Computed,
    bool FrameDataOnCard);
