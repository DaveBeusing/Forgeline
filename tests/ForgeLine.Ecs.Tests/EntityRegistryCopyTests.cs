using ForgeLine.Core;
using ForgeLine.Ecs;
using Xunit;

namespace ForgeLine.Ecs.Tests;

public sealed class EntityRegistryCopyTests
{
    private struct Place { public int X; }
    private struct Name { public string Text; }

    [Fact]
    public void ACopyStaysAsItWasWhileTheOriginalChanges()
    {
        var original = new EntityRegistry();
        EntityId first = original.CreateEntity(), second = original.CreateEntity();
        original.AddComponent(first, new Place { X = 1 });
        original.AddComponent(second, new Name { Text = "a" });
        var copy = new EntityRegistry();
        original.CopyTo(copy);

        original.GetComponent<Place>(first).X = 2;
        original.DestroyEntity(second);
        EntityId third = original.CreateEntity();
        original.AddComponent(third, new Place { X = 3 });

        Assert.Equal(1, copy.GetComponent<Place>(first).X);
        Assert.Equal("a", copy.GetComponent<Name>(second).Text);
        Assert.False(copy.IsAlive(third));
        Assert.Same(original, copy.Origin);
        Assert.Same(original, original.Origin);
    }

    [Fact]
    public void RepeatedCopiesFollowEveryKindOfChange()
    {
        var random = new Random(592);
        var original = new EntityRegistry(1);
        EntityRegistry[] copies = [new(), new()];
        var alive = new List<EntityId>();
        for (int round = 0; round < 400; round++)
        {
            for (int change = round % 90 == 89 ? 700 : random.Next(4); change > 0; change--)
            {
                EntityId entity = alive.Count == 0 || random.Next(3) == 0 ? Create() : alive[random.Next(alive.Count)];
                switch (random.Next(5))
                {
                    case 0: original.DestroyEntity(entity); alive.Remove(entity); break;
                    case 1 when !original.HasComponent<Place>(entity): original.AddComponent(entity, new Place { X = round }); break;
                    case 2: original.RemoveComponent<Place>(entity); break;
                    case 3 when original.HasComponent<Place>(entity): original.GetComponent<Place>(entity).X = -round; break;
                    case 4 when !original.HasComponent<Name>(entity): original.AddComponent(entity, new Name { Text = $"{round}" }); break;
                }
            }

            // Each copy misses some rounds, as when a frame stays behind.
            EntityRegistry copy = copies[random.Next(2)];
            original.CopyTo(copy);
            Assert.Equal(original.EntityCount, copy.EntityCount);
            Assert.Equal(Values(original), Values(copy));
            Assert.Equal(Texts(original), Texts(copy));
            Assert.All(alive, entity => Assert.True(copy.IsAlive(entity)));
        }

        EntityId Create()
        {
            EntityId entity = original.CreateEntity();
            alive.Add(entity);
            return entity;
        }
    }

    [Fact]
    public void OnlyAnEmptyRegistryOrAnEarlierCopyCanBecomeACopy()
    {
        EntityRegistry original = new(), other = new();
        other.CreateEntity();

        Assert.Throws<ArgumentException>(() => original.CopyTo(original));
        Assert.Throws<ArgumentException>(() => original.CopyTo(other));

        var copy = new EntityRegistry();
        original.CopyTo(copy);
        other.CopyTo(copy);
        Assert.Equal(1, copy.EntityCount);
        Assert.Same(other, copy.Origin);
    }

    [Fact]
    public void ACopyThatIsUsedAgainAllocatesNothing()
    {
        var original = new EntityRegistry();
        for (int i = 0; i < 500; i++) original.AddComponent(original.CreateEntity(), new Place { X = i });
        var copy = new EntityRegistry();
        original.CopyTo(copy);
        original.CopyTo(copy);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) original.CopyTo(copy);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static (EntityId, int)[] Values(EntityRegistry entities)
    {
        var values = new List<(EntityId, int)>();
        foreach (EntityId entity in entities.Query<Place>()) values.Add((entity, entities.GetComponent<Place>(entity).X));
        return [.. values];
    }

    private static (EntityId, string)[] Texts(EntityRegistry entities)
    {
        var values = new List<(EntityId, string)>();
        foreach (EntityId entity in entities.Query<Name>(QueryIterationOrder.StableByEntityIndex)) values.Add((entity, entities.GetComponent<Name>(entity).Text));
        return [.. values];
    }
}
