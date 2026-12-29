using System.Globalization;

namespace ForgeLine.UI;

/// <summary>Memory and processor threads of the computer, for advice on large maps.</summary>
public readonly record struct SkirmishMachine(long MemoryBytes, int Threads)
{
    private const double Gibibyte = 1024.0 * 1024 * 1024;
    /// <summary>Largest side up to which every supported computer is good enough.</summary>
    private const int UnlimitedSideInChunks = 16;
    private const int RecommendedThreads = 8;

    public static SkirmishMachine Current { get; } = new(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, Environment.ProcessorCount);

    /// <summary>Text for a size that this computer can hardly hold or takes long to prepare, or null.</summary>
    public string? AdviceFor(int sideInChunks)
    {
        if (sideInChunks <= UnlimitedSideInChunks) return null;
        int needed = RecommendedMemoryGibibytes(sideInChunks);
        // Windows keeps a part of the installed memory for itself, so a computer with 16 GB reports less.
        if (MemoryBytes >= needed * .9 * Gibibyte && Threads >= RecommendedThreads) return null;
        return SeededSkirmishText.Get("SizeAdvice").Replace("{0}", Number(needed), StringComparison.Ordinal)
            .Replace("{1}", Number((int)Math.Round(MemoryBytes / Gibibyte)), StringComparison.Ordinal)
            .Replace("{2}", Number(PreparationSeconds(sideInChunks)), StringComparison.Ordinal);

        static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    internal static int RecommendedMemoryGibibytes(int sideInChunks) => sideInChunks > 24 ? 16 : 12;

    /// <summary>Measured with four threads on a server processor: a part that needs one thread and a part that all but one share. A map is made and then checked.</summary>
    internal int PreparationSeconds(int sideInChunks)
    {
        double area = sideInChunks * sideInChunks / 1024.0;
        return (int)Math.Ceiling(2 * area * (3 + 21.0 / Math.Max(1, Threads - 1)) / 5) * 5;
    }
}
