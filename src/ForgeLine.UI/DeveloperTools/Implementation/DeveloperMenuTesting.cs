using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Presentation;

namespace ForgeLine.UI;

/// <summary>Shortcuts for test matches. They submit the same checked requests as the other sections.</summary>
public sealed partial class DeveloperMenuModel
{
    public const uint MaximumTestUnits = DeveloperRequest.MaximumValues;
    private static readonly double[] Amounts = [100, 500, 1_000, 5_000, 10_000, 100_000];
    private int _testUnit, _testOwner, _testResource, _testAmount = 1;
    private uint _testCount = 1;
    private bool _tickOwed;

    public DeveloperMenuChoice? TestUnit => Choice(DeveloperOperation.SpawnUnit, _testUnit);
    /// <summary>Null stands for all resources.</summary>
    public DeveloperMenuChoice? TestResource => _testResource == 0 ? null : Choice(DeveloperOperation.GrantResource, _testResource - 1);
    public MatchParticipantConfiguration? TestOwner => _participants.Length == 0 ? null : _participants[Math.Clamp(_testOwner, 0, _participants.Length - 1)];
    public uint TestCount => _testCount;
    public double TestAmount => Amounts[_testAmount];
    public bool HasViewCenter => _backend?.ViewCenter is not null;

    public void CycleTestUnit(int direction) => _testUnit = Cycle(_testUnit, direction, Choices(DeveloperOperation.SpawnUnit).Count);
    public void CycleTestOwner(int direction) => _testOwner = Cycle(_testOwner, direction, _participants.Length);
    public void CycleTestResource(int direction) => _testResource = Cycle(_testResource, direction, Choices(DeveloperOperation.GrantResource).Count + 1);
    public void AdjustTestCount(int direction) => _testCount = (uint)Math.Clamp((int)_testCount + direction, 1, (int)MaximumTestUnits);
    public void AdjustTestAmount(int direction) => _testAmount = Math.Clamp(_testAmount + direction, 0, Amounts.Length - 1);

    public bool? TestSwitch(DeveloperParameterId id) => Find(id, DeveloperTarget.Global)?.Observed.Value.AsBoolean();
    public void ToggleTestSwitch(DeveloperParameterId id)
    {
        if (WriteBlocked || Find(id, DeveloperTarget.Global) is not { } draft) return;
        draft.Value = DeveloperValue.FromBoolean(!draft.Observed.Value.AsBoolean()); draft.Dirty = true;
        ApplyParameter(id, DeveloperTarget.Global);
        _tickOwed = true;
    }
    public void SpawnTestUnits()
    {
        if (TestUnit is not { } unit || TestOwner is not { } owner || _backend?.ViewCenter is not { } view) return;
        var (x, y, z) = Position(view);
        Send(DeveloperOperation.SpawnUnit, DeveloperTarget.ForPlayer(owner.Player), DeveloperParameterId.None,
            [unit.Value, x, y, z, DeveloperValue.FromUInt32(_testCount)], Revision(DeveloperRevisionDomain.Simulation));
        _tickOwed = true;
    }
    /// <summary>Adds to the selected building or vehicle, or without a target to the Command Core of the chosen player.</summary>
    public void GrantTestResource(bool toSelection)
    {
        if (toSelection ? !_inspector.Entity.IsValid : TestOwner is null) return;
        Send(DeveloperOperation.GrantResource, toSelection ? DeveloperTarget.ForEntity(_inspector.Entity) : DeveloperTarget.ForPlayer(TestOwner!.Player),
            DeveloperParameterId.None, [TestResource?.Value ?? DeveloperValue.FromUInt32(0), DeveloperValue.FromUInt32((uint)DeveloperInventoryRole.Automatic),
                DeveloperValue.FromDouble(TestAmount)], Revision(DeveloperRevisionDomain.Simulation));
        _tickOwed = true;
    }
    // The open menu holds the match. A single tick lets the change take effect at once, so the next one can follow.
    private void RunOwedTick()
    {
        if (!_tickOwed) return;
        if (_inFlight is null || !_hostPaused) { _tickOwed = false; return; }
        if (!OwnsMenuPause || SessionWriteBlocked) return;
        _tickOwed = false;
        SessionCommand(DeveloperOperation.SingleStep, DeveloperValue.FromUInt32(1));
    }
    private IReadOnlyList<DeveloperMenuChoice> Choices(DeveloperOperation operation) =>
        _backend?.ActionForms.FirstOrDefault(f => f.Operation == operation)?.Fields[0].Choices ?? [];
    private DeveloperMenuChoice? Choice(DeveloperOperation operation, int index) =>
        Choices(operation) is { Count: > 0 } choices ? choices[Math.Clamp(index, 0, choices.Count - 1)] : null;
    private static int Cycle(int index, int direction, int count) => count == 0 ? 0 : (index + direction + count) % count;
    private static (DeveloperValue X, DeveloperValue Y, DeveloperValue Z) Position(Vector3 view) =>
        (DeveloperValue.FromDouble(Math.Round(view.X)), DeveloperValue.FromDouble(Math.Round(view.Y)), DeveloperValue.FromDouble(Math.Round(view.Z)));
}
