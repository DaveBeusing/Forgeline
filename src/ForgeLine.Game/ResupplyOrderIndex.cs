using ForgeLine.Core;
using ForgeLine.Ecs;

namespace ForgeLine.Game;

/// <summary>
/// Which provider each unit waits for, collected once per tick. Without it every unit in need would search
/// all orders again for every provider.
/// </summary>
internal sealed class ResupplyOrderIndex
{
    private readonly Dictionary<EntityId, EntityId> _providers = [];
    private readonly Dictionary<EntityId, int> _recipients = [];

    public void Rebuild(EntityRegistry entities)
    {
        _providers.Clear();
        _recipients.Clear();
        foreach (EntityId recipient in entities.Query<ResupplyOrder>())
            if (entities.IsAlive(recipient)) Set(recipient, entities.GetComponent<ResupplyOrder>(recipient).Provider);
    }

    public void Set(EntityId recipient, EntityId provider)
    {
        Remove(recipient);
        _providers.Add(recipient, provider);
        _recipients[provider] = _recipients.GetValueOrDefault(provider) + 1;
    }

    public void Remove(EntityId recipient)
    {
        if (_providers.Remove(recipient, out EntityId provider)) _recipients[provider]--;
    }

    public bool ServesAnother(EntityId provider, EntityId recipient) =>
        _recipients.GetValueOrDefault(provider) > (_providers.TryGetValue(recipient, out EntityId own) && own == provider ? 1 : 0);
}
