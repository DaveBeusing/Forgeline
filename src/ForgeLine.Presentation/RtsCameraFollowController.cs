using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>
/// Keeps the camera on the units that were selected when the player pressed the key. It only
/// reads displayed own units, so it can neither reveal a contact nor change the simulation.
/// </summary>
public sealed class RtsCameraFollowController(PlayerId player, UnitDefinitionCatalog units)
{
    /// <summary>Time constant that absorbs the step of the centre when a member is lost.</summary>
    public const float MemberLossSmoothingSeconds = 0.35f;
    private static readonly TimeSpan StartHint = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan EndHint = TimeSpan.FromSeconds(1.2);
    private readonly List<EntityId> _members = [];
    private SimulationSessionId _session;
    private ulong _keySequence;
    private Vector3 _center;
    private Vector3 _offset;
    private TimeSpan _feedbackRemaining;

    public string Feedback { get; private set; } = string.Empty;

    public IReadOnlyList<EntityId> Members => _members;

    /// <summary>Call once per frame after the snapshot and every camera jump of that frame.</summary>
    public void Update(InputState input, RenderWorld world, float alpha, RtsCamera camera, SelectionSet selection,
        TimeSpan elapsed, bool blocked = false, GameplayBindingRegistry? gameplayBindings = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        GameplayBindingRegistry bindings = gameplayBindings ?? GameplayBindingRegistry.Default;
        ulong sequence = input.KeyPressSequence(bindings.Key(GameplayAction.FollowSelection));
        bool pressed = input.WasKeyPressed(bindings.Key(GameplayAction.FollowSelection)) && sequence != _keySequence;
        _keySequence = sequence;
        _feedbackRemaining -= elapsed;
        if (_feedbackRemaining <= TimeSpan.Zero) Feedback = string.Empty;

        PresentationSnapshot? snapshot = world.CurrentSnapshot;
        if (snapshot is null || !snapshot.SessionId.IsSpecified || snapshot.SessionId != _session ||
            snapshot.PlayerExperience?.IsMatchComplete == true)
        {
            // Another session can reuse an entity id, so nothing carries over.
            if (_members.Count > 0) camera.StopFollowing();
            _members.Clear();
            Feedback = string.Empty;
            _session = snapshot?.SessionId ?? default;
            if (snapshot is null || !snapshot.SessionId.IsSpecified ||
                snapshot.PlayerExperience?.IsMatchComplete == true) return;
        }

        bool modified = input.IsKeyDown(PlatformKey.LeftControl) || input.IsKeyDown(PlatformKey.RightControl) ||
            input.IsKeyDown(PlatformKey.LeftShift) || input.IsKeyDown(PlatformKey.RightShift);
        pressed &= !blocked && !modified && !input.FocusLostThisFrame;
        if (_members.Count > 0 && (pressed || !camera.IsFollowing))
        {
            End(camera);
            return;
        }

        if (pressed) Start(world, alpha, selection, bindings);
        else if (_members.Count > 0) Advance(world, alpha, camera, elapsed);
        if (_members.Count > 0) camera.Follow(_center + _offset);
    }

    private void Start(RenderWorld world, float alpha, SelectionSet selection, GameplayBindingRegistry bindings)
    {
        _members.AddRange(selection.Entities);
        if (!TryCenter(world, alpha, out _center))
        {
            Show("SELECT UNITS TO FOLLOW", EndHint);
            return;
        }

        _offset = Vector3.Zero;
        Show($"FOLLOWING {Name(world)} / {bindings.Prompt(GameplayAction.FollowSelection)} OR PAN STOPS", StartHint);
    }

    private void Advance(RenderWorld world, float alpha, RtsCamera camera, TimeSpan elapsed)
    {
        int count = _members.Count;
        Vector3 previous = _center;
        if (!TryCenter(world, alpha, out Vector3 center))
        {
            End(camera);
            return;
        }

        _center = center;
        if (_members.Count != count) _offset += previous - center;
        _offset *= MathF.Exp(-(float)elapsed.TotalSeconds / MemberLossSmoothingSeconds);
    }

    // Drops members that are no longer living own units on screen; without any the centre is undefined.
    private bool TryCenter(RenderWorld world, float alpha, out Vector3 center)
    {
        Vector3 sum = default;
        int kept = 0;
        for (int i = 0; i < _members.Count; i++)
        {
            EntityId entity = _members[i];
            if (!world.TryGetInterpolatedInstance(entity, alpha, out RenderInstance instance) ||
                !instance.UnitFeature.IsSpecified || !RtsCameraFocusController.OwnedLive(instance, player)) continue;
            sum += instance.Transform.Position;
            _members[kept++] = entity;
        }

        _members.RemoveRange(kept, _members.Count - kept);
        center = kept > 0 ? sum / kept : default;
        return kept > 0;
    }

    private string Name(RenderWorld world)
    {
        UnitId common = default;
        foreach (EntityId entity in _members)
        {
            _ = world.TryGetInterpolatedInstance(entity, 1.0f, out RenderInstance instance);
            if (common.IsSpecified && common != instance.UnitFeature.Unit) return $"{_members.Count} UNITS";
            common = instance.UnitFeature.Unit;
        }

        string name = units.TryGet(common, out UnitDefinition? definition) ? definition.DisplayName.ToUpperInvariant() : "UNIT";
        return _members.Count == 1 ? name : $"{_members.Count} X {name}";
    }

    private void End(RtsCamera camera)
    {
        camera.StopFollowing();
        _members.Clear();
        Show("CAMERA FOLLOW ENDED", EndHint);
    }

    private void Show(string text, TimeSpan duration)
    {
        Feedback = text;
        _feedbackRemaining = duration;
    }
}
