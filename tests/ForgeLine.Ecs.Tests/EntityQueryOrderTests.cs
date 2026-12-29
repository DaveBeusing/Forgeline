using ForgeLine.Core;
using ForgeLine.Ecs;
using Xunit;

namespace ForgeLine.Ecs.Tests;

public sealed class EntityQueryOrderTests
{
    private struct Place { public int X; }
    private struct Name { public int Length; }

    [Fact]
    public void QueriesInEntityOrderVisitEveryMemberOnce()
    {
        var random = new Random(610);
        var original = new EntityRegistry(1);
        var copy = new EntityRegistry();
        var alive = new List<EntityId>();
        for (int round = 0; round < 300; round++)
        {
            for (int change = random.Next(30); change > 0; change--)
            {
                EntityId entity = alive.Count == 0 || random.Next(3) == 0 ? Create() : alive[random.Next(alive.Count)];
                switch (random.Next(5))
                {
                    case 0: original.DestroyEntity(entity); alive.Remove(entity); break;
                    case 1 when !original.HasComponent<Place>(entity): original.AddComponent(entity, new Place { X = round }); break;
                    case 2: original.RemoveComponent<Place>(entity); break;
                    case 3 when !original.HasComponent<Name>(entity): original.AddComponent(entity, new Name { Length = round }); break;
                    case 4: original.RemoveComponent<Name>(entity); break;
                }
            }

            original.CopyTo(copy);
            foreach (EntityRegistry registry in new[] { original, copy })
            {
                Assert.Equal(alive.Where(registry.HasComponent<Place>).Order(), Single(registry));
                Assert.Equal(alive.Where(entity => registry.HasComponent<Place>(entity) && registry.HasComponent<Name>(entity)).Order(),
                    Pair(registry));
            }
        }

        Assert.True(alive.Count > 200, "The entities must fill several words of the member bits.");

        EntityId Create()
        {
            EntityId entity = original.CreateEntity();
            alive.Add(entity);
            return entity;
        }
    }

    private static List<EntityId> Single(EntityRegistry registry)
    {
        var found = new List<EntityId>();
        foreach (EntityId entity in registry.Query<Place>(QueryIterationOrder.StableByEntityIndex)) found.Add(entity);
        return found;
    }

    private static List<EntityId> Pair(EntityRegistry registry)
    {
        var found = new List<EntityId>();
        foreach (EntityId entity in registry.Query<Place, Name>(QueryIterationOrder.StableByEntityIndex)) found.Add(entity);
        return found;
    }
}
