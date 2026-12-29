using Xunit;

namespace ForgeLine.World.Tests;

public sealed class ChunkWorkTests
{
    [Fact]
    public void ResultsKeepTheirOrder()
    {
        int[] results = ChunkWork.Run(500, index =>
        {
            if (index % 50 == 0) Thread.Sleep(1);
            return index * 3;
        }, TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Range(0, 500).Select(index => index * 3), results);
        Assert.Empty(ChunkWork.Run(0, index => index, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AnErrorInOneChunkArrivesUnchanged() =>
        Assert.Equal("chunk 7", Assert.Throws<InvalidDataException>(() => ChunkWork.Run(20,
            index => index == 7 ? throw new InvalidDataException("chunk 7") : index, TestContext.Current.CancellationToken)).Message);

    [Fact]
    public void CancellationStopsTheWork()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => ChunkWork.Run(20, index => index, cancellation.Token));
    }
}
