using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Input;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public readonly record struct RtsCameraState(
    Vector3 Target,
    float YawRadians,
    float PitchRadians,
    float Distance,
    bool HasPointerPosition,
    Vector2 PointerPosition);

public sealed class RtsCamera
{
    private const float RadiansToDegrees = 180.0f / MathF.PI;

    private RtsCameraSettings _settings;

    private bool _hasPointerPosition;
    private Vector2 _pointerPosition;

    // Input changes these goals; the public properties are the displayed camera that
    // rendering, picking and placement use. Without smoothing both are always equal.
    private Vector3 _goalTarget;
    private float _goalYaw;
    private float _goalPitch;
    private float _pitchOffset;
    private float _goalDistance;
    private bool _gliding;
    private Vector3 _followTarget;

    // With terrain attached, the lift is the part of Target.Y that only keeps the camera
    // clear of the ground. It is recomputed every update and never eased or carried over.
    private ITerrainQuery? _terrain;
    private float _clearanceLift;

    public RtsCamera(RtsCameraSettings? settings = null)
    {
        _settings = settings ?? new RtsCameraSettings();
        _settings.Validate();

        Target = _settings.InitialTarget;
        YawRadians = NormalizeAngle(_settings.InitialYawRadians);
        PitchRadians = Math.Clamp(
            _settings.InitialPitchRadians,
            _settings.MinimumPitchRadians,
            _settings.MaximumPitchRadians);
        Distance = Math.Clamp(
            _settings.InitialDistance,
            _settings.MinimumDistance,
            _settings.MaximumDistance);
        AdoptDisplayedState();
    }

    public RtsCameraSettings Settings => _settings;

    public void ConfigureControls(bool edgeScrollEnabled, float panSpeedMultiplier,
        bool zoomToPointerEnabled, float smoothingTimeSeconds)
    {
        var settings = _settings with { EdgeScrollEnabled = edgeScrollEnabled,
            BasePanSpeedUnitsPerSecond = 42 * panSpeedMultiplier,
            ZoomToPointerEnabled = zoomToPointerEnabled, SmoothingTimeSeconds = smoothingTimeSeconds };
        settings.Validate();
        _settings = settings;
        if (smoothingTimeSeconds <= 0.0f)
        {
            Settle();
            KeepClearOfTerrain();
        }
    }

    /// <summary>
    /// Follows this terrain and stays inside its bounds from the next update on. Applied
    /// states are kept exactly, so a camera that only replays states needs no terrain.
    /// </summary>
    public void AttachTerrain(ITerrainQuery terrain) =>
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));

    public Vector3 Target { get; private set; }

    /// <summary>Height of the ground plane under the target, without any clearance lift.</summary>
    public float GroundHeight => Target.Y - _clearanceLift;

    /// <summary>True from <see cref="Follow"/> until panning, a jump or <see cref="StopFollowing"/> ends it.</summary>
    public bool IsFollowing { get; private set; }

    public float YawRadians { get; private set; }

    public float PitchRadians { get; private set; }

    public float Distance { get; private set; }

    /// <summary>Near plane of the displayed view. It moves out with the camera, faster above the tactical distances.</summary>
    public float NearPlane => _settings.Overview is { } overview
        ? MathF.Max(_settings.NearPlane, MathF.Min(Distance, overview.StartDistance) * overview.TacticalNearPlaneShare +
            MathF.Max(0.0f, Distance - overview.StartDistance) * overview.NearPlaneShare)
        : _settings.NearPlane;

    /// <summary>Far plane of the displayed view. It moves only where a large map needs it.</summary>
    public float FarPlane => _settings.Overview is { } overview
        ? MathF.Max(_settings.FarPlane, Distance + overview.MapReach)
        : _settings.FarPlane;

    public Vector3 Position => Target - GetViewForward() * Distance;

    public Vector3 GroundForward => GetGroundForward(YawRadians);

    public Vector3 GroundRight => GetGroundRight(YawRadians);

    public void Update(
        RtsCameraInputFrame input,
        float deltaSeconds,
        int viewportWidth,
        int viewportHeight)
    {
        ValidateViewport(viewportWidth, viewportHeight);

        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        }

        if (input.HasPointerPosition)
        {
            _hasPointerPosition = true;
            _pointerPosition = input.PointerPosition;
        }

        RemoveClearanceLift();

        bool smooth = _settings.SmoothingTimeSeconds > 0.0f;
        Vector2 pan = input.Pan;
        if (_settings.EdgeScrollEnabled &&
            input.HasPointerPosition &&
            IsInsideViewport(input.PointerPosition, viewportWidth, viewportHeight))
        {
            pan += GetEdgeScroll(
                input.PointerPosition,
                viewportWidth,
                viewportHeight) *
                _settings.EdgeScrollSpeedMultiplier;
        }

        bool dragged = input.DragPan && input.PointerDelta != Vector2.Zero;
        if (_gliding &&
            (pan != Vector2.Zero || dragged || input.Rotation != 0.0f ||
             input.Pitch != 0.0f || input.ZoomSteps != 0.0f))
        {
            // Manual input takes over from where the camera is, not from the focus destination.
            _gliding = false;
            _goalTarget = Target;
        }

        if (IsFollowing && (pan != Vector2.Zero || dragged))
        {
            IsFollowing = false;
            _goalTarget = Target;
        }

        float startYaw = _goalYaw;
        float startPitch = _goalPitch;
        if (input.Rotation != 0.0f && deltaSeconds > 0.0f)
        {
            _goalYaw = NormalizeAngle(
                _goalYaw +
                input.Rotation *
                _settings.RotationSpeedRadiansPerSecond *
                deltaSeconds);
        }

        if (input.Pitch != 0.0f && deltaSeconds > 0.0f)
        {
            _goalPitch = Math.Clamp(
                _goalPitch +
                input.Pitch *
                _settings.PitchSpeedRadiansPerSecond *
                deltaSeconds,
                _settings.MinimumPitchRadians,
                _settings.MaximumPitchRadians);
            _pitchOffset = _goalPitch - GetBasePitch(_goalDistance);
        }

        if (input.ZoomSteps != 0.0f)
        {
            if (!float.IsFinite(input.ZoomSteps))
            {
                throw new ArgumentOutOfRangeException(nameof(input));
            }

            float previousDistance = _goalDistance;
            float previousPitch = _goalPitch;
            _goalDistance = Math.Clamp(
                GetZoomedDistance(previousDistance, input.ZoomSteps),
                _settings.MinimumDistance,
                _settings.MaximumDistance);
            FollowPitchCurve();

            // The pitch jumps with the distance and eases with it, unlike a held pitch key.
            startPitch += _goalPitch - previousPitch;

            // A followed target stays in the middle, so it is also the centre of the zoom.
            if (_settings.ZoomToPointerEnabled && input.HasPointerPosition && !IsFollowing)
            {
                // The pointed ground point is Target + offset * Distance. Easing target and
                // distance with the same factor therefore keeps it fixed on every frame. Where
                // the pitch follows the distance, the point is exact once the motion ends.
                Vector3 offset = GetPointerGroundOffset(
                    input.PointerPosition,
                    viewportWidth,
                    viewportHeight,
                    _goalPitch);
                _goalTarget += offset * (previousDistance - _goalDistance);
                if (previousPitch != _goalPitch)
                {
                    _goalTarget += (GetPointerGroundOffset(
                        input.PointerPosition,
                        viewportWidth,
                        viewportHeight,
                        previousPitch) - offset) * previousDistance;
                }
            }
        }

        // Discrete zoom changes the goal at once; panning moves it evenly over the frame.
        _goalTarget = PlaceOnTerrain(_goalTarget);
        Vector3 startTarget = _goalTarget;
        if (IsFollowing)
        {
            _goalTarget = PlaceOnTerrain(_followTarget);
        }

        if (pan != Vector2.Zero && deltaSeconds > 0.0f)
        {
            if (pan.LengthSquared() > 1.0f)
            {
                pan = Vector2.Normalize(pan);
            }

            float panSpeed = _settings.BasePanSpeedUnitsPerSecond * GetZoomScale(_goalDistance);
            _goalTarget +=
                (GetGroundRight(_goalYaw) * pan.X + GetGroundForward(_goalYaw) * pan.Y) *
                panSpeed *
                deltaSeconds;
            _goalTarget = PlaceOnTerrain(_goalTarget);
        }

        Vector3 drag = Vector3.Zero;
        if (dragged)
        {
            float dragScale =
                _settings.DragPanUnitsPerPixelAtReferenceDistance *
                GetZoomScale(_goalDistance);

            drag =
                -GetGroundRight(_goalYaw) * input.PointerDelta.X * dragScale +
                GetGroundForward(_goalYaw) * input.PointerDelta.Y * dragScale;
        }

        if (smooth)
        {
            Ease(startTarget, startYaw, startPitch, deltaSeconds);
        }

        // Dragging holds the ground, so it never lags behind the pointer. Only the ground
        // height below the new position is eased.
        Vector3 beforeDrag = _goalTarget;
        if (dragged)
        {
            _goalTarget = PlaceOnTerrain(_goalTarget + drag);
        }

        if (smooth)
        {
            Target += new Vector3(_goalTarget.X - beforeDrag.X, 0.0f, _goalTarget.Z - beforeDrag.Z);
            SettleWhenClose();
        }
        else
        {
            Settle();
        }

        KeepClearOfTerrain();
    }

    public CameraMatrices GetMatrices(int viewportWidth, int viewportHeight)
    {
        ValidateViewport(viewportWidth, viewportHeight);

        Vector3 position = Position;
        Matrix4x4 view = Matrix4x4.CreateLookAt(position, Target, Vector3.UnitY);
        Matrix4x4 projection = GraphicsDepth.CreatePerspectiveFieldOfView(
            _settings.VerticalFieldOfViewRadians,
            viewportWidth / (float)viewportHeight,
            NearPlane,
            FarPlane);

        return new CameraMatrices(view, projection, view * projection);
    }

    public CameraRay ScreenPointToWorldRay(
        Vector2 screenPoint,
        int viewportWidth,
        int viewportHeight)
    {
        CameraMatrices matrices = GetMatrices(viewportWidth, viewportHeight);

        if (!Matrix4x4.Invert(matrices.ViewProjection, out Matrix4x4 inverse))
        {
            throw new InvalidOperationException("The RTS camera view-projection matrix is not invertible.");
        }

        float x = (2.0f * screenPoint.X / viewportWidth) - 1.0f;
        float y = 1.0f - (2.0f * screenPoint.Y / viewportHeight);

        Vector3 nearPoint = Unproject(new Vector3(x, y, GraphicsDepth.Near), inverse);
        Vector3 farPoint = Unproject(new Vector3(x, y, GraphicsDepth.Background), inverse);
        Vector3 direction = Vector3.Normalize(farPoint - nearPoint);

        return new CameraRay(Position, direction);
    }

    public bool TryScreenPointToWorldOnHorizontalPlane(
        Vector2 screenPoint,
        float worldY,
        int viewportWidth,
        int viewportHeight,
        out Vector3 worldPoint)
    {
        if (!float.IsFinite(worldY))
        {
            throw new ArgumentOutOfRangeException(nameof(worldY));
        }

        CameraRay ray = ScreenPointToWorldRay(
            screenPoint,
            viewportWidth,
            viewportHeight);

        if (MathF.Abs(ray.Direction.Y) <= 1e-6f)
        {
            worldPoint = default;
            return false;
        }

        float distance = (worldY - ray.Origin.Y) / ray.Direction.Y;
        if (!float.IsFinite(distance) || distance < 0.0f)
        {
            worldPoint = default;
            return false;
        }

        worldPoint = ray.Origin + ray.Direction * distance;
        return true;
    }

    public ScreenProjection WorldToScreen(
        Vector3 worldPoint,
        int viewportWidth,
        int viewportHeight)
    {
        CameraMatrices matrices = GetMatrices(viewportWidth, viewportHeight);
        Vector4 clip = Vector4.Transform(new Vector4(worldPoint, 1.0f), matrices.ViewProjection);

        if (!float.IsFinite(clip.W) || clip.W <= 0.0f)
        {
            return new ScreenProjection(Vector2.Zero, float.NaN, false);
        }

        var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        var screen = new Vector2(
            (ndc.X + 1.0f) * 0.5f * viewportWidth,
            (1.0f - ndc.Y) * 0.5f * viewportHeight);

        bool visible =
            ndc.X >= -1.0f && ndc.X <= 1.0f &&
            ndc.Y >= -1.0f && ndc.Y <= 1.0f &&
            ndc.Z >= 0.0f && ndc.Z <= 1.0f;

        return new ScreenProjection(screen, ndc.Z, visible);
    }

    /// <summary>Moves the camera to a target at once.</summary>
    public void CenterOn(
        Vector3 target)
    {
        RequireFinite(target);
        Target = PlaceOnTerrain(target);
        _goalTarget = Target;
        _gliding = false;
        IsFollowing = false;
        KeepClearOfTerrain();
    }

    /// <summary>
    /// Eases to a target when smoothing is on, otherwise moves at once. Any manual
    /// camera input stops the motion at the displayed position.
    /// </summary>
    public void GlideTo(
        Vector3 target)
    {
        if (_settings.SmoothingTimeSeconds <= 0.0f)
        {
            CenterOn(target);
            return;
        }

        RequireFinite(target);
        _goalTarget = target;
        _gliding = true;
        IsFollowing = false;
    }

    /// <summary>
    /// Keeps a moving target in the middle. Call it with the new position before each update.
    /// Zoom, rotation and pitch stay free; panning, dragging and every jump end following.
    /// </summary>
    public void Follow(
        Vector3 target)
    {
        RequireFinite(target);
        _followTarget = target;
        _gliding = false;
        IsFollowing = true;
    }

    /// <summary>Ends following at the displayed position.</summary>
    public void StopFollowing()
    {
        if (!IsFollowing)
        {
            return;
        }

        IsFollowing = false;
        _goalTarget = Target with { Y = GroundHeight };
    }

    /// <summary>Drops a manual pitch change and returns to the pitch of the current distance.</summary>
    public void ResetPitch()
    {
        _pitchOffset = 0.0f;
        FollowPitchCurve();
        if (_settings.SmoothingTimeSeconds <= 0.0f)
        {
            PitchRadians = _goalPitch;
            KeepClearOfTerrain();
        }
    }

    public RtsCameraState CaptureState() =>
        new(
            Target,
            YawRadians,
            PitchRadians,
            Distance,
            _hasPointerPosition,
            _pointerPosition);

    public void ApplyState(in RtsCameraState state)
    {
        if (!float.IsFinite(state.Target.X) ||
            !float.IsFinite(state.Target.Y) ||
            !float.IsFinite(state.Target.Z) ||
            !float.IsFinite(state.YawRadians) ||
            !float.IsFinite(state.PitchRadians) ||
            !float.IsFinite(state.Distance))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        Target = state.Target;
        YawRadians = NormalizeAngle(state.YawRadians);
        PitchRadians = Math.Clamp(
            state.PitchRadians,
            _settings.MinimumPitchRadians,
            _settings.MaximumPitchRadians);
        Distance = Math.Clamp(
            state.Distance,
            _settings.MinimumDistance,
            _settings.MaximumDistance);
        _hasPointerPosition = state.HasPointerPosition;
        _pointerPosition = state.PointerPosition;
        AdoptDisplayedState();
    }

    public RtsCameraDiagnostics GetDiagnostics() =>
        new(
            Position,
            Target,
            YawRadians * RadiansToDegrees,
            PitchRadians * RadiansToDegrees,
            Distance,
            _hasPointerPosition,
            _pointerPosition);

    private void AdoptDisplayedState()
    {
        _clearanceLift = 0.0f;
        _goalTarget = Target;
        _goalYaw = YawRadians;
        _goalPitch = PitchRadians;
        _goalDistance = Distance;
        _pitchOffset = PitchRadians - GetBasePitch(Distance);
        _gliding = false;
        IsFollowing = false;
    }

    private void Settle()
    {
        _clearanceLift = 0.0f;
        Target = _goalTarget;
        YawRadians = _goalYaw;
        PitchRadians = _goalPitch;
        Distance = _goalDistance;
        _gliding = false;
    }

    private void Ease(Vector3 startTarget, float startYaw, float startPitch, float deltaSeconds)
    {
        if (deltaSeconds <= 0.0f)
        {
            return;
        }

        // Exact first-order response to a goal that moves evenly from start to end, so the
        // result does not depend on how the elapsed time is divided into frames.
        float ratio = _settings.SmoothingTimeSeconds / deltaSeconds;
        float decay = MathF.Exp(-1.0f / ratio);
        float carry = ratio * (1.0f - decay);

        Target = _goalTarget + (Target - startTarget) * decay - (_goalTarget - startTarget) * carry;
        Distance = _goalDistance + (Distance - _goalDistance) * decay;
        PitchRadians = _goalPitch + (PitchRadians - startPitch) * decay - (_goalPitch - startPitch) * carry;
        YawRadians = NormalizeAngle(
            _goalYaw +
            NormalizeAngle(YawRadians - startYaw) * decay -
            NormalizeAngle(_goalYaw - startYaw) * carry);
    }

    private void SettleWhenClose()
    {
        // Ends the motion after a bounded time and lets an idle camera stop publishing frames.
        float tolerance = _goalDistance * 0.00005f;
        if (Vector3.DistanceSquared(Target, _goalTarget) <= tolerance * tolerance &&
            MathF.Abs(Distance - _goalDistance) <= tolerance &&
            MathF.Abs(PitchRadians - _goalPitch) <= 0.00005f &&
            MathF.Abs(NormalizeAngle(YawRadians - _goalYaw)) <= 0.00005f)
        {
            Settle();
        }
    }

    private void RemoveClearanceLift()
    {
        Target -= new Vector3(0.0f, _clearanceLift, 0.0f);
        _clearanceLift = 0.0f;
    }

    // Raises the whole view where the ground behind the target is higher than the camera.
    private void KeepClearOfTerrain()
    {
        RemoveClearanceLift();
        if (_terrain is null)
        {
            return;
        }

        Vector3 position = Position;
        if (TrySampleNearestHeight(position.X, position.Z, out float height))
        {
            _clearanceLift = MathF.Max(0.0f, height + _settings.MinimumTerrainClearance - position.Y);
            Target += new Vector3(0.0f, _clearanceLift, 0.0f);
        }
    }

    // Limits a target to the map and puts it on the ground. Close up, it may pass the edge
    // by the full margin, which leaves room around border positions; the margin closes
    // toward the maximum distance, where the surrounding view already shows the edge.
    private Vector3 PlaceOnTerrain(Vector3 target)
    {
        if (_terrain is null)
        {
            return target;
        }

        float range = _settings.MaximumDistance - _settings.MinimumDistance;
        float margin = range > 0.0f
            ? _settings.MapEdgeMargin * (_settings.MaximumDistance - _goalDistance) / range
            : 0.0f;
        AxisAlignedBounds bounds = _terrain.WorldBounds;
        float minimumX = bounds.Minimum.X, maximumX = bounds.Maximum.X;
        float minimumZ = bounds.Minimum.Z, maximumZ = bounds.Maximum.Z;
        if (_settings.Overview is { } overview && _goalDistance > overview.StartDistance)
        {
            // Over the second half of the range the target moves to the map centre, so that
            // the maximum distance always shows the complete map.
            float half = MathF.Max(_settings.MaximumDistance * 0.5f, overview.StartDistance);
            float inset = half < _settings.MaximumDistance
                ? Math.Clamp((_goalDistance - half) / (_settings.MaximumDistance - half), 0.0f, 1.0f)
                : 0.0f;
            margin -= inset * margin;
            float limitX = (maximumX - minimumX) * (0.5f * inset), limitZ = (maximumZ - minimumZ) * (0.5f * inset);
            minimumX += limitX;
            minimumZ += limitZ;
            // Both sides meet in the centre, where rounding may put the minimum above the maximum.
            maximumX = MathF.Max(minimumX, maximumX - limitX);
            maximumZ = MathF.Max(minimumZ, maximumZ - limitZ);
        }

        target.X = Math.Clamp(target.X, minimumX - margin, maximumX + margin);
        target.Z = Math.Clamp(target.Z, minimumZ - margin, maximumZ + margin);
        if (TrySampleNearestHeight(target.X, target.Z, out float height))
        {
            target.Y = height;
        }

        return target;
    }

    private bool TrySampleNearestHeight(float x, float z, out float height)
    {
        // The maximum edge itself belongs to the next, missing chunk.
        const float Inset = 0.01f;
        AxisAlignedBounds bounds = _terrain!.WorldBounds;
        return _terrain.TrySampleHeight(
            Math.Clamp(x, bounds.Minimum.X, bounds.Maximum.X - Inset),
            Math.Clamp(z, bounds.Minimum.Z, bounds.Maximum.Z - Inset),
            out height);
    }

    // Offset from the target to the pointed ground point, per unit of camera distance.
    private Vector3 GetPointerGroundOffset(Vector2 pointer, int viewportWidth, int viewportHeight, float pitch)
    {
        float tangent = MathF.Tan(_settings.VerticalFieldOfViewRadians * 0.5f);
        float x = ((2.0f * pointer.X / viewportWidth) - 1.0f) * tangent * viewportWidth / viewportHeight;
        float y = (1.0f - (2.0f * pointer.Y / viewportHeight)) * tangent;

        Vector3 forward = GetViewForward(_goalYaw, pitch);
        Vector3 right = GetGroundRight(_goalYaw);
        Vector3 ray = forward + right * x + Vector3.Cross(right, forward) * y;

        // Rays near or above the horizon have no usable ground point; limit their pull.
        const float MaximumOffset = 4.0f;
        if (ray.Y >= -0.0001f)
        {
            Vector3 horizontal = new(ray.X, 0.0f, ray.Z);
            return horizontal.LengthSquared() > 0.0f
                ? Vector3.Normalize(horizontal) * MaximumOffset
                : Vector3.Zero;
        }

        Vector3 offset = ray * (forward.Y / ray.Y) - forward;
        offset.Y = 0.0f;
        float length = offset.Length();
        return length > MaximumOffset ? offset * (MaximumOffset / length) : offset;
    }

    private static void RequireFinite(Vector3 target)
    {
        if (!float.IsFinite(target.X) ||
            !float.IsFinite(target.Y) ||
            !float.IsFinite(target.Z))
        {
            throw new ArgumentOutOfRangeException(
                nameof(target));
        }
    }

    internal static Vector3 GetGroundForward(float yaw) =>
        Vector3.Normalize(new Vector3(MathF.Sin(yaw), 0.0f, MathF.Cos(yaw)));

    private static Vector3 GetGroundRight(float yaw) =>
        Vector3.Normalize(Vector3.Cross(GetGroundForward(yaw), Vector3.UnitY));

    private Vector3 GetViewForward() => GetViewForward(YawRadians, PitchRadians);

    private static Vector3 GetViewForward(float yaw, float pitch)
    {
        float cosPitch = MathF.Cos(pitch);
        return Vector3.Normalize(
            new Vector3(
                MathF.Sin(yaw) * cosPitch,
                MathF.Sin(pitch),
                MathF.Cos(yaw) * cosPitch));
    }

    private float GetZoomScale(float distance)
    {
        // The overview keeps the screen speed that the limit gives at its start.
        float maximum = _settings.Overview is { } overview
            ? _settings.MaximumPanSpeedScale * MathF.Max(1.0f, distance / overview.StartDistance)
            : _settings.MaximumPanSpeedScale;
        return Math.Clamp(
            distance / _settings.PanReferenceDistance,
            _settings.MinimumPanSpeedScale,
            maximum);
    }

    private void FollowPitchCurve()
    {
        if (_settings.Overview is not null)
        {
            _goalPitch = Math.Clamp(
                GetBasePitch(_goalDistance) + _pitchOffset,
                _settings.MinimumPitchRadians,
                _settings.MaximumPitchRadians);
        }
    }

    // Shallow close to the ground, the initial pitch at tactical distances, steep in the overview.
    private float GetBasePitch(float distance)
    {
        float pitch = _settings.InitialPitchRadians;
        if (_settings.Overview is not { } overview)
        {
            return pitch;
        }

        if (distance < overview.CloseRangeDistance)
        {
            return Blend(overview.CloseRangeDistance, _settings.MinimumDistance, overview.ClosePitchRadians);
        }

        return distance > overview.StartDistance
            ? Blend(overview.StartDistance, _settings.MaximumDistance, overview.PitchRadians)
            : pitch;

        float Blend(float from, float to, float end)
        {
            float t = from == to ? 1.0f : Math.Clamp(MathF.Log(distance / from) / MathF.Log(to / from), 0.0f, 1.0f);
            return pitch + (end - pitch) * t * t * (3.0f - 2.0f * t);
        }
    }

    // Steps count on one scale across both step sizes, so equal steps out and in return to
    // the same distance.
    private float GetZoomedDistance(float distance, float steps)
    {
        float plain = distance * MathF.Pow(_settings.ZoomFactorPerStep, steps);
        if (_settings.Overview is not { } overview ||
            distance <= overview.StartDistance && plain <= overview.StartDistance)
        {
            return plain;
        }

        float near = -MathF.Log(_settings.ZoomFactorPerStep);
        float far = -MathF.Log(overview.ZoomFactorPerStep);
        float logarithm = MathF.Log(distance / overview.StartDistance);
        float position = logarithm / (logarithm > 0.0f ? far : near) - steps;
        return overview.StartDistance * MathF.Exp(position * (position > 0.0f ? far : near));
    }

    private Vector2 GetEdgeScroll(
        Vector2 pointer,
        int viewportWidth,
        int viewportHeight)
    {
        float zone = Math.Min(
            _settings.EdgeScrollZonePixels,
            MathF.Min(viewportWidth, viewportHeight) * 0.5f);

        if (zone <= 0.0f)
        {
            return Vector2.Zero;
        }

        float x = 0.0f;
        float y = 0.0f;

        if (pointer.X < zone)
        {
            x = -1.0f + (pointer.X / zone);
        }
        else if (pointer.X > viewportWidth - zone)
        {
            x = (pointer.X - (viewportWidth - zone)) / zone;
        }

        if (pointer.Y < zone)
        {
            y = 1.0f - (pointer.Y / zone);
        }
        else if (pointer.Y > viewportHeight - zone)
        {
            y = -((pointer.Y - (viewportHeight - zone)) / zone);
        }

        return new Vector2(x, y);
    }

    private static Vector3 Unproject(Vector3 normalizedDevicePoint, Matrix4x4 inverse)
    {
        Vector4 world = Vector4.Transform(
            new Vector4(normalizedDevicePoint, 1.0f),
            inverse);

        if (!float.IsFinite(world.W) || MathF.Abs(world.W) <= float.Epsilon)
        {
            throw new InvalidOperationException("The RTS camera projection produced an invalid homogeneous point.");
        }

        return new Vector3(world.X, world.Y, world.Z) / world.W;
    }

    private static bool IsInsideViewport(Vector2 point, int width, int height) =>
        point.X >= 0.0f &&
        point.Y >= 0.0f &&
        point.X < width &&
        point.Y < height;

    private static void ValidateViewport(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
    }

    private static float NormalizeAngle(float radians)
    {
        float normalized = radians % MathF.Tau;

        if (normalized < -MathF.PI)
        {
            normalized += MathF.Tau;
        }
        else if (normalized > MathF.PI)
        {
            normalized -= MathF.Tau;
        }

        return normalized;
    }
}
