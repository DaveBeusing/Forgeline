using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Navigation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class CompletedPathsTests
{
    [Fact]
    public void RoutesAreHandedOverInTheOrderOfTheirRequests()
    {
        var completed = new CompletedPaths();
        ulong first = completed.Reserve(), second = completed.Reserve();
        completed.Add(Result(3));
        completed.Add(second, Result(2));
        completed.Add(first, Result(1));

        Assert.Equal(1UL, Take(completed));
        completed.Add(Result(4));
        Assert.Equal(2UL, Take(completed));
        Assert.Equal(3UL, Take(completed));
        Assert.Equal(4UL, Take(completed));
        Assert.False(completed.TryTake(out _));
    }

    private static ulong Take(CompletedPaths completed)
    {
        Assert.True(completed.TryTake(out NavigationPathResult result));
        return result.Request.RequestId;
    }

    private static NavigationPathResult Result(ulong request) =>
        new(new(request, new EntityId(1, 1), Vector3.Zero, Vector3.One, NavigationCapabilities.For(NavigationMovementClass.Infantry), new(1)), default!, TimeSpan.Zero);
}
