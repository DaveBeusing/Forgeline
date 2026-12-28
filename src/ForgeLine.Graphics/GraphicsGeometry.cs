namespace ForgeLine.Graphics;

public enum GraphicsVertexElementFormat
{
    Float2,
    Float3,
    Float4,
    /// <summary>Four 32-bit numbers without conversion, for packed bits.</summary>
    UInt4,
    /// <summary>Two 32-bit numbers without conversion.</summary>
    UInt2
}

public enum GraphicsVertexInputRate
{
    PerVertex,
    PerInstance
}

public readonly record struct GraphicsVertexElement(
    string SemanticName,
    int SemanticIndex,
    GraphicsVertexElementFormat Format,
    int OffsetInBytes,
    int InputSlot = 0,
    GraphicsVertexInputRate InputRate = GraphicsVertexInputRate.PerVertex,
    int InstanceStepRate = 0)
{
    internal void Validate()
    {
        if (!Enum.IsDefined(Format)) throw new ArgumentOutOfRangeException(nameof(Format));
        if (!Enum.IsDefined(InputRate)) throw new ArgumentOutOfRangeException(nameof(InputRate));
        if (string.IsNullOrWhiteSpace(SemanticName))
        {
            throw new ArgumentException(
                "A vertex semantic name is required.",
                nameof(SemanticName));
        }

        if (SemanticIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SemanticIndex));
        }

        if (OffsetInBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(OffsetInBytes));
        }

        if (InputSlot < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(InputSlot));
        }

        if (InstanceStepRate < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(InstanceStepRate));
        }

        if (InputRate == GraphicsVertexInputRate.PerVertex &&
            InstanceStepRate != 0)
        {
            throw new ArgumentException(
                "Per-vertex elements must use an instance step rate of zero.",
                nameof(InstanceStepRate));
        }

        if (InputRate == GraphicsVertexInputRate.PerInstance &&
            InstanceStepRate <= 0)
        {
            throw new ArgumentException(
                "Per-instance elements must use a positive instance step rate.",
                nameof(InstanceStepRate));
        }
    }
}

public enum GraphicsIndexFormat
{
    SixteenBit,
    ThirtyTwoBit
}
