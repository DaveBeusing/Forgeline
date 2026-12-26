using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

/// <summary>One entry of a buffer for <see cref="IGraphicsCommandContext.DispatchIndirect"/>. A shader can write it.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphicsDispatchArguments(uint GroupsX, uint GroupsY, uint GroupsZ)
{
    public const int SizeInBytes = 12;
}

/// <summary>One entry of a buffer for <see cref="IGraphicsCommandContext.DrawIndirect"/>. A shader can write it.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphicsDrawArguments(uint VertexCount, uint InstanceCount, uint StartVertex, uint StartInstance)
{
    public const int SizeInBytes = 16;
}

/// <summary>One entry of a buffer for <see cref="IGraphicsCommandContext.DrawIndexedIndirect"/>. A shader can write it.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphicsDrawIndexedArguments(uint IndexCount, uint InstanceCount, uint StartIndex, int BaseVertex, uint StartInstance)
{
    public const int SizeInBytes = 20;
}
