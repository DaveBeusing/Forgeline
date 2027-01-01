using System.Runtime.CompilerServices;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>
/// Lets the renderers of a device start with coarse textures and meshes and load finer ones while they draw.
/// Without it everything is loaded in full before the first picture, as captures and comparisons need it.
/// </summary>
/// <param name="BudgetBytes">Memory for all textures and meshes together.</param>
/// <param name="DetailBytes">
/// What finer levels get at least, even if what always stays fills the budget. The content grows, and a budget that leaves no
/// room for detail loads and drops the same levels all the time.
/// </param>
public readonly record struct AssetStreamingSettings(long BudgetBytes, long DetailBytes = 0)
{
    /// <summary>
    /// The least that a quality level gets. A coarse level of everything always stays, so that nothing is ever missing.
    /// With the corners of all models it needs about 230 MB for the content of today, even if the budget is smaller.
    /// </summary>
    public const long SmallestBudget = 128L * 1024 * 1024;
    private const long Megabyte = 1024 * 1024;
    /// <summary>
    /// Room for everything that a flight over five fronts shows at Low, so nothing is loaded twice. The busiest picture needs half of it.
    /// </summary>
    internal const long LeastDetail = 192 * Megabyte;

    /// <summary>
    /// The budget of a quality level, but never more than a third of the memory that the system leaves to the game. The room for
    /// detail is never more than a sixth of it.
    /// </summary>
    public static AssetStreamingSettings For(RenderQuality quality, ulong? availableBytes)
    {
        long budget = quality switch { RenderQuality.Low => 256, RenderQuality.Medium => 512, RenderQuality.High => 1024, _ => 2048 } * Megabyte;
        long detail = LeastDetail;
        if (availableBytes is { } available)
        {
            budget = Math.Min(budget, (long)Math.Min(available / 3, long.MaxValue));
            detail = Math.Min(detail, (long)Math.Min(available / 6, long.MaxValue));
        }
        return new(Math.Max(budget, SmallestBudget), detail);
    }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(BudgetBytes, nameof(BudgetBytes));
        ArgumentOutOfRangeException.ThrowIfNegative(DetailBytes, nameof(DetailBytes));
    }

    private static readonly ConditionalWeakTable<IGraphicsDevice, StrongBox<AssetStreamingSettings>> Devices = new();

    /// <summary>Call before the renderers are created. Null loads everything in full again.</summary>
    public static void Configure(IGraphicsDevice graphics, AssetStreamingSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        settings?.Validate();
        Devices.Remove(graphics);
        if (settings is { } value) Devices.Add(graphics, new(value));
    }

    internal static AssetStreamingSettings? Of(IGraphicsDevice graphics) => Devices.TryGetValue(graphics, out StrongBox<AssetStreamingSettings>? box) ? box.Value : null;
}

/// <param name="ResidentBytes">Memory of all textures and meshes, in the units in which the graphics card hands it out.</param>
/// <param name="Waiting">Levels that the picture needs and that are not there yet.</param>
/// <param name="Loaded">Finer levels that have arrived since the start.</param>
/// <param name="Dropped">Levels that made room for others.</param>
/// <param name="Bias">How many times everything was made half as fine, because the budget is too small for the picture.</param>
public readonly record struct AssetStreamingDiagnostics(long BudgetBytes, long ResidentBytes, long BaseBytes, int Waiting, long Loaded, long Dropped, int Bias);
