namespace ForgeLine.Graphics;

/// <summary>How a pass uses a target. The barrier before the pass follows from it.</summary>
internal enum FrameTargetUse
{
    RenderTarget,
    DepthWrite,
    UnorderedAccess,
    PixelShaderRead,
    ShaderRead,
    CopySource,
    CopyTarget,
    Present
}

/// <summary>One content of a target. Every pass that writes the target produces the next number, starting with one.</summary>
internal readonly record struct FrameTargetContent(int Target, int Number)
{
    internal FrameTargetContent Next => new(Target, Number + 1);
}

/// <summary>A target as declared. External targets, such as the back buffer, bring their own memory.</summary>
internal readonly record struct FrameGraphTarget(string Name, GraphicsFrameTargetDescriptor Description, bool External, bool KeepAfterFrame);

/// <summary>Collects what passes read and write. Passes may be declared in any order.</summary>
internal sealed class FrameGraphBuilder
{
    private readonly List<FrameGraphTarget> _targets = [];
    private readonly List<FrameGraphPassDeclaration> _passes = [];

    internal IReadOnlyList<FrameGraphTarget> Targets => _targets;
    internal IReadOnlyList<FrameGraphPassDeclaration> Passes => _passes;

    /// <summary>Returns the first content, which a pass still has to write.</summary>
    internal FrameTargetContent AddTarget(string name, GraphicsFrameTargetDescriptor description, bool external = false,
        bool keepAfterFrame = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _targets.Add(new(name, description, external, keepAfterFrame));
        return new(_targets.Count - 1, 1);
    }

    internal FrameGraphPassDeclaration AddPass(string name, GraphicsTimingPass timing = GraphicsTimingPass.Other)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var pass = new FrameGraphPassDeclaration(_passes.Count, name, timing);
        _passes.Add(pass);
        return pass;
    }

    internal FrameGraph Build() => FrameGraph.Build(this);
}

internal sealed class FrameGraphPassDeclaration(int index, string name, GraphicsTimingPass timing)
{
    internal readonly record struct Access(FrameTargetContent Content, FrameTargetUse Use, bool Writes, bool NeedsPrevious);

    private readonly List<Access> _accesses = [];

    internal int Index { get; } = index;
    internal string Name { get; } = name;
    internal GraphicsTimingPass Timing { get; } = timing;
    internal bool LeavesTheFrame { get; private set; }
    internal IReadOnlyList<Access> Accesses => _accesses;

    internal FrameGraphPassDeclaration Reads(FrameTargetContent content, FrameTargetUse use)
    {
        if (IsWrite(use)) throw Invalid($"cannot read with {use}");
        return Add(new(content, use, false, true));
    }

    /// <summary>Fills the target anew. What was in it before is lost.</summary>
    internal FrameGraphPassDeclaration Writes(FrameTargetContent content, FrameTargetUse use)
    {
        if (!IsWrite(use)) throw Invalid($"cannot write with {use}");
        return Add(new(content, use, true, false));
    }

    /// <summary>Draws on top of the given content and so produces the next one.</summary>
    internal FrameGraphPassDeclaration Changes(FrameTargetContent content, FrameTargetUse use)
    {
        if (!IsWrite(use)) throw Invalid($"cannot write with {use}");
        return Add(new(content.Next, use, true, true));
    }

    /// <summary>The result is used outside the frame, so the pass is never dropped.</summary>
    internal FrameGraphPassDeclaration UsedOutsideTheFrame() { LeavesTheFrame = true; return this; }

    internal static bool IsWrite(FrameTargetUse use) =>
        use is FrameTargetUse.RenderTarget or FrameTargetUse.DepthWrite or FrameTargetUse.UnorderedAccess;

    private FrameGraphPassDeclaration Add(Access access)
    {
        if (access.Content.Number < 1) throw Invalid("names a target content that cannot exist");
        foreach (Access other in _accesses)
            if (other.Content.Target == access.Content.Target) throw Invalid("uses the same target twice");
        _accesses.Add(access);
        return this;
    }

    private InvalidOperationException Invalid(string reason) => new($"Pass '{Name}' {reason}.");
}
