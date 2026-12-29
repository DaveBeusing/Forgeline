using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class ResupplyOrderIndexTests
{
    [Fact]
    public void TheIndexAnswersLikeASearchThroughAllOrders()
    {
        var random = new Random(610);
        var entities = new EntityRegistry();
        EntityId[] units = [.. Enumerable.Range(0, 12).Select(_ => entities.CreateEntity())];
        var orders = new ResupplyOrderIndex();
        for (int round = 0; round < 2000; round++)
        {
            EntityId unit = units[random.Next(units.Length)], provider = units[random.Next(4)];
            if (random.Next(3) == 0)
            {
                if (entities.HasComponent<ResupplyOrder>(unit)) entities.RemoveComponent<ResupplyOrder>(unit);
                orders.Remove(unit);
            }
            else
            {
                var order = new ResupplyOrder(provider, SimulationTick.Zero, SimulationTick.Zero);
                if (entities.HasComponent<ResupplyOrder>(unit)) entities.SetComponent(unit, order);
                else entities.AddComponent(unit, order);
                orders.Set(unit, provider);
            }

            if (random.Next(20) == 0) orders.Rebuild(entities);
            foreach (EntityId candidate in units)
            foreach (EntityId recipient in units)
                Assert.Equal(units.Any(other => other != recipient && entities.TryGetComponent(other, out ResupplyOrder order) &&
                    order.Provider == candidate), orders.ServesAnother(candidate, recipient));
        }
    }
}
