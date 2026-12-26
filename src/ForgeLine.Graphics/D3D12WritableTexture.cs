using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

internal sealed class D3D12WritableTexture : IGraphicsWritableTexture
{
    private readonly ID3D12Resource _resource;
    // One view of all mips, then a readable and a writable view for each mip.
    private readonly int[] _descriptors;
    private readonly ResourceStates[] _states;
    private readonly bool[] _written;

    internal D3D12WritableTexture(D3D12GraphicsDevice owner, GraphicsWritableTextureDescription description, ID3D12Resource resource,
        int[] descriptors, GraphicsResourceRetirement.Resource lifetime)
    {
        Owner = owner;
        Description = description;
        _resource = resource;
        _descriptors = descriptors;
        Lifetime = lifetime;
        _states = new ResourceStates[description.MipCount];
        Array.Fill(_states, ResourceStates.UnorderedAccess);
        _written = new bool[description.MipCount];
    }

    public GraphicsWritableTextureDescription Description { get; }
    internal D3D12GraphicsDevice Owner { get; }
    internal GraphicsResourceRetirement.Resource Lifetime { get; }
    internal ID3D12Resource Resource { get { Lifetime.ThrowIfDisposed(); return _resource; } }

    internal int ReadDescriptor(int? mip) => _descriptors[mip is { } level ? 1 + 2 * level : 0];
    internal int WriteDescriptor(int mip) => _descriptors[2 + 2 * mip];

    /// <summary>Makes one mip or all of them ready for the next use and waits for writes before it.</summary>
    internal void Use(ID3D12GraphicsCommandList commands, int? mip, ResourceStates state)
    {
        int first = mip ?? 0, end = mip is { } single ? single + 1 : _states.Length;
        bool waitForWrites = false;
        for (int level = first; level < end; level++)
        {
            if (_states[level] != state)
            {
                commands.ResourceBarrierTransition(Resource, _states[level], state, (uint)level);
                _states[level] = state;
            }
            else waitForWrites |= _written[level];
            _written[level] = state == ResourceStates.UnorderedAccess;
        }
        if (waitForWrites) commands.ResourceBarrierUnorderedAccessView(Resource);
    }

    public void Dispose() => Owner.RetireResource(Lifetime);
}
