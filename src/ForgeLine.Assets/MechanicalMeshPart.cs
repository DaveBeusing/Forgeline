namespace ForgeLine.Assets;

public enum MechanicalMotionKind
{
    Static,
    TurretYaw,
    Cannon,
    Wheel,
    Fan,
    Radar,
    Door,
    Crane,
    InfantryStride,
    /// <summary>A straight piece of a track. Its links go one length ahead and start again. Rate is the direction, 0 ahead and a quarter turn up.</summary>
    TrackRun,
    /// <summary>A track around a wheel. Travel is the angle of one link.</summary>
    TrackWrap,
    Antenna,
    Hatch,
    Spade,
    /// <summary>A side door. It opens together with the spade, but around its upright edge.</summary>
    Gate,
    /// <summary>A missile on its launcher. Rate is its number, beginning with 1. While it is loaded it comes forward by travel.</summary>
    Missile,
    /// <summary>The blades of a rotor. They fade when they are fast, and an effect draws the disc that is left. Rate is radians per second at full speed. Travel is 0 for an upright axis and 1 for one from side to side.</summary>
    Rotor,
    /// <summary>A leg with its wheel. In the air it turns by rate radians into the hull and disappears there.</summary>
    Gear,
    /// <summary>Something below the wings of an aircraft. Rate is 5 times the kind of the load, plus how many have to be left to see it. The missiles of a fighter follow from 15 on.</summary>
    Store
}

/// <summary>A triangle range in the existing mesh, in mesh-local coordinates.</summary>
public sealed record MechanicalMeshPart(
    string Name,
    int FirstIndex,
    int IndexCount,
    int Parent,
    MechanicalMotionKind Motion,
    string? Socket,
    float Rate = 1,
    float Travel = 0);

public static class MechanicalMeshValidation
{
    public const int MaximumParts = 32;

    public static void Validate(IReadOnlyList<MechanicalMeshPart> parts,
        IReadOnlyList<AssetSocket> sockets, int? indexCount = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(sockets);
        if (parts.Count > MaximumParts)
            throw new InvalidDataException("Mechanical mesh exceeds the 32-part limit.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        int next = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            MechanicalMeshPart part = parts[i];
            if (part is null || string.IsNullOrWhiteSpace(part.Name) || !names.Add(part.Name) ||
                part.FirstIndex != next || part.IndexCount <= 0 || part.IndexCount % 3 != 0 ||
                part.Parent < -1 || part.Parent >= i || !Enum.IsDefined(part.Motion) ||
                !float.IsFinite(part.Rate) || MathF.Abs(part.Rate) > 20 ||
                !float.IsFinite(part.Travel) || MathF.Abs(part.Travel) > 2)
                throw new InvalidDataException("Mechanical parts require unique names, contiguous triangles, finite bounded motion and preceding parents.");
            if (part.Motion != MechanicalMotionKind.Static &&
                !sockets.Any(socket => socket.IsValid && socket.Name == part.Socket))
                throw new InvalidDataException($"Mechanical part '{part.Name}' requires a valid authored socket.");
            next = checked(next + part.IndexCount);
        }
        if (parts.Count > 0 && indexCount.HasValue && next != indexCount.Value)
            throw new InvalidDataException("Mechanical parts must cover the complete compiled mesh exactly once.");
    }
}
