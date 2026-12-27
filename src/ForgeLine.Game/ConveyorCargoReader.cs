using System.Runtime.InteropServices;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;

namespace ForgeLine.Game;

/// <summary>The cargo of the belts that changed since the last reading. Several readings can be collected in one.</summary>
public sealed class ConveyorCargoChanges
{
    internal List<(InventoryId Buffer, IReadOnlyList<InventoryResourceQuantity> Resources)> Items { get; } = [];

    /// <summary>True when everything that was known before no longer counts.</summary>
    internal bool Restarted { get; private set; }

    public void Clear()
    {
        Items.Clear();
        Restarted = false;
    }

    internal void Restart()
    {
        Items.Clear();
        Restarted = true;
    }
}

/// <summary>
/// Reads the cargo on the belts of one player from the live inventories. Only belts whose cargo changed cost more
/// than a comparison.
/// </summary>
public sealed class ConveyorCargoReader(PlayerId owner)
{
    private const int UnusedBuffers = 256;
    private readonly Dictionary<InventoryId, ulong> _revisions = [];
    private EntityRegistry? _registry;
    private InventoryStore? _inventories;

    public void Read(EntityRegistry entities, InventoryStore? inventories, ConveyorCargoChanges changes)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(changes);
        if (!ReferenceEquals(entities, _registry) || !ReferenceEquals(inventories, _inventories)) Restart(changes);
        _registry = entities;
        _inventories = inventories;
        // Buffers of belts that no longer exist are forgotten from time to time.
        if (Scan(entities, inventories, changes) + UnusedBuffers >= _revisions.Count) return;
        Restart(changes);
        Scan(entities, inventories, changes);
    }

    private int Scan(EntityRegistry entities, InventoryStore? inventories, ConveyorCargoChanges changes)
    {
        int buffers = 0;
        if (inventories is null) return buffers;
        foreach (EntityId entity in entities.Query<ConveyorFlowState>())
        {
            if (!entities.TryGetComponent(entity, out ConveyorPiece piece) || piece.Owner != owner) continue;
            InventoryId buffer = entities.GetComponent<ConveyorFlowState>(entity).Buffer;
            if (!inventories.Contains(buffer)) continue;
            buffers++;
            ulong revision = inventories.GetRevision(buffer);
            ref ulong known = ref CollectionsMarshal.GetValueRefOrAddDefault(_revisions, buffer, out bool found);
            if (found && known == revision) continue;
            known = revision;
            changes.Items.Add((buffer, Array.AsReadOnly(inventories.GetResourceQuantities(buffer))));
        }
        return buffers;
    }

    private void Restart(ConveyorCargoChanges changes)
    {
        _revisions.Clear();
        changes.Restart();
    }
}
