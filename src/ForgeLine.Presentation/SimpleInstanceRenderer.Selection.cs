using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.RenderSubmission;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// Visits every object once per frame and decides for all views together what is drawn. Detail level,
// material, color and moving parts depend on the main camera only, so the views share them.
public sealed partial class SimpleInstanceRenderer
{
    private readonly SelectionView[] _views = new SelectionView[SpatialSubmissionIndex.MaximumViews];
    private readonly ViewFrustum[] _viewFrusta = new ViewFrustum[SpatialSubmissionIndex.MaximumViews];
    private int _viewCount;
    private const float SmallestCasterTexels = 1.5f;
    private SelectionInput _selectionInput;
    private SelectionFrame _selectionFrame;
    private bool _selectionPrepared;
    /// <summary>How often objects were visited since this renderer exists. One per prepared frame is the goal.</summary>
    internal long Selections { get; private set; }

    private readonly Matrix4x4[] _partTransforms = new Matrix4x4[MechanicalMeshValidation.MaximumParts];
    private readonly PooledSubmissionList<SelectedPart> _selectedParts = new();
    private readonly PooledSubmissionList<InstanceRenderData> _partData = new();
    private readonly List<PartGroup> _partGroups = [];
    private readonly Dictionary<PartGroupKey, int> _partGroupLookup = [];
    private readonly List<SelectedLod> _selectedLods = [];
    // The object whose parts are being added, and how a plant stood in the last picture.
    private (EntityId Entity, uint Identity, int First) _partEntity;
    private Matrix4x4? _partSway;

    private readonly Dictionary<string, int> _passMeshes = new(StringComparer.Ordinal);
    private readonly List<SelectedMesh> _passMeshEntries = [];
    private readonly Dictionary<AssetId, int> _passMeshIds = [];
    private readonly Dictionary<string, int> _passMaterials = new(StringComparer.Ordinal);
    private readonly List<RuntimeMaterialResources> _passMaterialEntries = [];
    private readonly Dictionary<AssetId, int> _passMaterialIds = [];

    private void SelectPrepared(in SelectionInput input, in GraphicsShadowCascades? shadow)
    {
        _selectionPrepared = false;
        BeginViews(input, main: true);
        if (shadow is { } cascades)
            for (int i = 0; i < cascades.Count; i++) AddView(cascades[i].ViewProjection, main: false);
        Select(input);
        _selectionPrepared = true;
    }

    /// <summary>Returns the prepared view. Callers that record without preparing get their own selection.</summary>
    private int ResolveView(in SelectionInput input, Matrix4x4? shadow)
    {
        if (_selectionPrepared && _selectionInput.Matches(input, compareParticles: !shadow.HasValue))
            for (int view = 0; view < _viewCount; view++)
                if (_views[view].IsMain != shadow.HasValue && (!shadow.HasValue || _views[view].ViewProjection == shadow.Value)) return view;
        _selectionPrepared = false;
        BeginViews(input, main: !shadow.HasValue);
        if (shadow is { } projection) AddView(projection, main: false);
        Select(input);
        return 0;
    }

    private void InvalidateSelection()
    {
        _selectionPrepared = false; _selectionInput = default;
    }

    private void BeginViews(in SelectionInput input, bool main)
    {
        _viewCount = 0;
        if (main) AddView(input.Matrices.ViewProjection, main: true);
    }

    private void AddView(in Matrix4x4 viewProjection, bool main)
    {
        _viewFrusta[_viewCount] = ViewFrustum.FromViewProjection(viewProjection);
        // Only parallel light has texels of one size.
        bool parallel = viewProjection.M14 == 0 && viewProjection.M24 == 0 && viewProjection.M34 == 0;
        int resolution = main || !parallel ? 0 : _graphics.DirectionalShadows.Resolution;
        float scale = new Vector3(viewProjection.M11, viewProjection.M21, viewProjection.M31).Length() * resolution / 2;
        _views[_viewCount++] = new()
        {
            ViewProjection = viewProjection, IsMain = main,
            SmallestCaster = resolution > 0 && float.IsFinite(scale) && scale > 0 ? SmallestCasterTexels / scale : 0
        };
    }

    private void Select(in SelectionInput input)
    {
        long started = Stopwatch.GetTimestamp();
        RenderWorld world = input.World;
        RtsCamera camera = input.Camera;
        _selectionInput = input;
        Selections++;
        ResetSelection();

        var session = world.CurrentSnapshot?.SessionId ?? default;
        WorldLodHistory worldHistory = _worldLods.GetValue(world, static _ => new WorldLodHistory());
        if (worldHistory.Session != session) { worldHistory.Cameras.Clear(); worldHistory.Session = session; }
        _activeLodHistory = worldHistory.Cameras.GetValue(camera, static _ => new CameraLodHistory());

        int allViews = (1 << _viewCount) - 1, mainViews = 0;
        for (int view = 0; view < _viewCount; view++) if (_views[view].IsMain) mainViews |= 1 << view;
        bool spatialCulling = _clusterCulling && world.InstanceCount <= SpatialSubmissionIndex.MaximumRetainedRoots;
        if (spatialCulling)
        {
            _spatialVisibility.Update(world);
            _spatialVisibility.Query(_viewFrusta.AsSpan(0, _viewCount), world.InstanceCount);
            for (int view = 0; view < _viewCount; view++)
            {
                _views[view].ClusterTests = _spatialVisibility.ClusterCount;
                _views[view].RejectedClusters = _spatialVisibility.RejectedClustersOf(view);
                _views[view].ClusterCulled = _spatialVisibility.RejectedRootsOf(view);
            }
        }
        else if (world.InstanceCount > SpatialSubmissionIndex.MaximumRetainedRoots) _spatialVisibility.Clear();
        _snapshotIndexBytes = world.IndexRetainedBytes + _spatialVisibility.RetainedBytes;
        _preparedRoots.Begin(world, input.Alpha, input.PresentationSeconds);

        _selectionFrame = new()
        {
            CameraPosition = camera.Position,
            SceneryShare = DecorationSource?.DetailShare(camera) ?? RtsOverviewDetail.SceneryShare(camera),
            UnitScale = RtsOverviewDetail.UnitScale(camera),
            MainViews = mainViews
        };
        int index = -1, clusterViews = allViews;
        var candidates = _spatialVisibility.Candidates();
        while (spatialCulling ? candidates.MoveNext() : ++index < world.InstanceCount)
        {
            int views = allViews;
            if (spatialCulling) { index = candidates.Current; if (_viewCount > 1) views = _spatialVisibility.CandidateViews(index); }
            else if (_clusterCulling)
            {
                if (index % 32 == 0)
                {
                    clusterViews = 0;
                    int roots = Math.Min(32, world.InstanceCount - index);
                    for (int view = 0; view < _viewCount; view++)
                    {
                        _views[view].ClusterTests++;
                        if (world.ClusterVisible(index, _viewFrusta[view])) clusterViews |= 1 << view;
                        else { _views[view].RejectedClusters++; _views[view].ClusterCulled += roots; }
                    }
                    if (clusterViews == 0) { index += roots - 1; continue; }
                }
                views = clusterViews;
            }
            for (int view = 0; view < _viewCount; view++) if ((views & 1 << view) != 0) _views[view].Candidates++;
            SelectRoot(input, index, views);
        }
        _selectionInterpolations = _preparedRoots.Interpolations;
        _selectionPoseHits = _preparedRoots.Hits;
        double milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _selectionMilliseconds += milliseconds;
        if (_decorationPass) DecorationCullingMilliseconds = milliseconds;
    }

    /// <summary>False if the shadow would be smaller than the texels of this view, or if an earlier view already shows all of it.</summary>
    private bool CastsInto(int view, in AxisAlignedBounds bounds)
    {
        if ((bounds.Maximum - bounds.Minimum).LengthSquared() < _views[view].SmallestCaster * _views[view].SmallestCaster) return false;
        for (int earlier = 0; earlier < view; earlier++)
            if (!_views[earlier].IsMain && DirectionalShadowProjection.Covers(_views[earlier].ViewProjection, bounds)) return false;
        return true;
    }

    private void SelectRoot(in SelectionInput input, int index, int views)
    {
        ref readonly PreparedRoot root = ref _preparedRoots.Get(input.World, index);
        int visible = 0, batched = 0;
        if (_runtimeAssets is null || root.Instance.ResourceField is not { } field)
        {
            SelectInstance(input, root.Instance, root.Bounds, root.Transform, index, views, false, ref visible, ref batched);
            return;
        }
        // A rich deposit is one object made of several pieces.
        RenderInstance rootInstance = root.Instance;
        for (int piece = 0; piece < field.Clusters.Count; piece++)
        {
            ResourceDepositFieldCluster mineral = field.Clusters[piece];
            RenderInstance instance = rootInstance with
            {
                Transform = mineral.Transform,
                ResourceField = null,
                WorldFeature = FieldResourceFeature(rootInstance.WorldFeature, mineral),
                DebugIdentity = 0xD000_0000U + (uint)mineral.Ordinal
            };
            SelectInstance(input, instance, ResourceDepositFieldComposition.Bounds(instance.Transform), instance.Transform.ToMatrix(),
                index, views, true, ref visible, ref batched);
        }
    }

    private void SelectInstance(in SelectionInput input, in RenderInstance instance, in AxisAlignedBounds bounds, in Matrix4x4 baseTransform,
        int rootIndex, int views, bool fieldPiece, ref int rootVisible, ref int rootBatched)
    {
        ref SelectionFrame frame = ref _selectionFrame;
        if (instance.BuildingFeature.IsCollapsing && !AnimateCollapses) return;
        bool effect = instance.VfxFeature.IsSpecified, decal = instance.DecalFeature.IsSpecified;
        if ((views & ~frame.MainViews) != 0 && (effect || decal || instance.WorldFeature.Kind == WorldPresentationKind.Decal ||
            !instance.InfrastructureFeature.CastsShadow || _decorationPass && !ChunkDecorationChunk.CastsShadow(instance)))
            views &= frame.MainViews;
        if (views == 0 || (instance.Visibility & RenderVisibilityMask.World) == 0 || !_vegetation.Includes(instance, frame.CameraPosition) ||
            !instance.Mesh.IsValid || !instance.Material.IsValid) return;
        bool unit = instance.UnitFeature.IsSpecified;
        float sceneryScale = unit ? frame.UnitScale : VegetationRenderSettings.OverviewScale(instance, frame.SceneryShare);
        if (sceneryScale <= 0) return;

        if (effect && ++frame.EffectRequests > PresentationExtractor.MaximumSnapshotEffects) return;
        if (instance.WorldFeature.Kind == WorldPresentationKind.ResourceDeposit && !ValidResourceTransform(instance.Transform))
        {
            AddResourceDiagnostics(views, new ResourceDepositRenderDiagnostics() with { InvalidTransforms = 1 });
            return;
        }
        if ((views & frame.MainViews) != 0 && input.Particles?.Replaces(instance) == true && (views &= ~frame.MainViews) == 0) return;
        if (effect && ++frame.FallbackEffects > (input.Particles?.MaximumMeshFallbackEffects ?? 128)) return;

        bool finite = Finite(bounds.Minimum) && Finite(bounds.Maximum), vegetation = instance.WorldFeature.Kind == WorldPresentationKind.Vegetation;
        for (int view = 0; view < _viewCount; view++)
        {
            int bit = 1 << view;
            if ((views & bit) == 0) continue;
            _views[view].BoundsTests++;
            if (finite && (!_viewFrusta[view].Intersects(bounds) || !_views[view].IsMain && !CastsInto(view, bounds))) { views &= ~bit; continue; }
            if ((rootVisible & bit) == 0) _views[view].Visible++;
            if (vegetation) _views[view].VisibleVegetation++;
        }
        if (views == 0) return;
        int firstViews = views & ~rootVisible;
        rootVisible |= views;

        float diameter = ScreenSpaceLod.ProjectedDiameter(instance.Transform.Position,
            PresentationBounds.ResolveLocalHalfExtents(instance).Length(), input.Matrices, input.Height);
        var lodKey = (instance.Entity, instance.DebugIdentity);
        bool lodIdentity = instance.Entity.IsValid || instance.DebugIdentity != 0;
        int previousLod = lodIdentity && _activeLodHistory!.Current.TryGetValue(lodKey, out int retained) ? retained : 0;
        SelectedLook look = default;
        look.Mesh = look.Material = look.Attachment = look.Turret = -1;
        look.RetainedLod = look.ShadowMesh = look.FadeMesh = -1;
        bool drawn = ResolveLook(input, instance, diameter, previousLod, views, firstViews, ref look);
        if (look.RetainedLod >= 0 && lodIdentity && (views & frame.MainViews) != 0) _selectedLods.Add(new(lodKey, look.RetainedLod));
        if (!drawn) return;

        bool textured = look.Material >= 0 && (look.Mesh < 0 || MeshOf(look.Mesh).SupportsTexturedMaterial);
        if (decal && (look.Mesh < 0 || !textured || MaterialOf(look.Material).UsesDevelopmentFallback || !float.IsFinite(instance.DecalFeature.Opacity)))
        {
            for (int view = 0; view < _viewCount; view++) if ((views & 1 << view) != 0) _views[view].SkippedDecals++;
            return;
        }

        Vector4 color = ResolveColor(instance, look.Material >= 0 ? MaterialOf(look.Material).BaseColorFactor : null);
        if (decal) color.W *= Math.Clamp(instance.DecalFeature.Opacity, 0, .65f);
        Matrix4x4 transform = baseTransform;
        bool moves = _motionPipeline is not null && (views & frame.MainViews) != 0 && !decal && instance.Entity.IsValid &&
            (unit || effect || instance.BuildingFeature.IsSpecified || instance.MechanicalPose.IsSpecified);
        Matrix4x4? swayed = null;
        if (input.PresentationSeconds is { } seconds && VegetationVisualMotion.Applies(instance))
        {
            transform = VegetationVisualMotion.Transform(instance, diameter, seconds);
            if (_motionPipeline is not null && (views & frame.MainViews) != 0 && _motionSeconds is { } earlier)
                swayed = VegetationVisualMotion.Transform(instance, diameter, earlier);
            if (diameter > 18)
                for (int view = 0; view < _viewCount; view++) if ((views & 1 << view) != 0) _views[view].AnimatedVegetation++;
        }
        if (instance.Decoration.IsCrop)
            transform = Matrix4x4.CreateScale(1, DecorationSettings.GroundCover.CropHeight(Vector3.Distance(instance.Transform.Position, frame.CameraPosition)), 1) * transform;
        if (sceneryScale < 1)
        {
            transform = Matrix4x4.CreateScale(sceneryScale) * transform;
            swayed = swayed is { } plant ? Matrix4x4.CreateScale(sceneryScale) * plant : null;
        }
        if (instance.Decoration.IsSpecified)
        {
            Matrix4x4 normalization = DecorationNormalization(instance.Decoration, look.Mesh >= 0 ? _passMeshEntries[look.Mesh].Id : default);
            transform = normalization * transform;
            if (swayed is { } plant) swayed = normalization * plant;
            color *= new Vector4(instance.Decoration.Tint, instance.Decoration.Tint, instance.Decoration.Tint, 1);
        }
        bool infrastructure = instance.InfrastructureFeature.IsSpecified;
        if (infrastructure) transform = InfrastructurePresentationCatalog.AdjustWorldTransform(instance.InfrastructureFeature, transform);

        float motion = MechanicalDetailWeight(diameter, look.Building ? 150 : 90, _lodDiameterScale);
        _partEntity = (instance.Entity, instance.DebugIdentity, _movingParts.Count);
        _partSway = swayed;
        var part = new PartSource
        {
            Moves = moves || swayed.HasValue && swayed.Value != transform,
            Root = rootIndex, Views = (byte)views, Foreground = unit || effect,
            Decal = textured && (decal || instance.WorldFeature.Kind == WorldPresentationKind.Decal),
            Material = textured ? look.Material : -1, Color = color, Motion = motion, Diameter = diameter,
            Light = unit && !instance.UnitFeature.IsWreck ? _lighting.UnitLight :
                infrastructure && !instance.InfrastructureFeature.CastsShadow ? GroundLit : 0,
            SkinDetail = instance.MechanicalPose.Infantry.IsSpecified
                ? MechanicalDetailWeight(diameter, SkinPresentationBounds.DetailThreshold(instance), _lodDiameterScale) : -1
        };
        if (look.Forest) { AddForest(transform, look, part, frame.MainViews); goto batched; }
        AddParts(instance, transform, look.Mesh, part);
        if (look.Turret >= 0)
            AddParts(instance, CreateArticulatedTransform(transform, look.TurretPivot, instance.UnitFeature.AimYawRadians * motion), look.Turret, part);
        if (look.Attachment >= 0)
        {
            if (look.Building) AddPart(transform, look.Attachment, -1, part with { Foreground = false, Decal = false, SkinDetail = -1 });
            else AddParts(instance, transform, look.Attachment, part);
        }
    batched:
        for (int view = 0; view < _viewCount; view++)
            if ((views & ~rootBatched & 1 << view) != 0) _views[view].BatchedRoots++;
        rootBatched |= views;
    }

    /// <summary>Chooses detail level, meshes and material. Returns false if the object has no picture at this moment.</summary>
    private bool ResolveLook(in SelectionInput input, in RenderInstance instance, float diameter, int previousLod, int views, int firstViews,
        ref SelectedLook look)
    {
        string? material = null;
        if (instance.UnitFeature.IsSpecified)
        {
            var lod = (UnitAssetLod)SkinPresentationBounds.SelectLod(instance, diameter, previousLod, _lodDiameterScale);
            UnitPresentationDefinition definition = UnitPresentationCatalog.Get(instance.UnitFeature.Unit);
            material = definition.MaterialAssetId;
            bool wreck = instance.UnitFeature.IsWreck;
            look.Mesh = FindMesh(wreck && !(lod == UnitAssetLod.Lod0 && instance.MechanicalPose.Infantry is { IsSpecified: true, Action: InfantryAction.Death })
                ? UnitPresentationCatalog.ResolveWreckAssetId(instance.UnitFeature) : definition.GetMeshAssetId(lod));
            if (look.Mesh < 0 && _runtimeAssets is not null && lod != UnitAssetLod.Lod0 && !wreck)
            {
                lod = UnitAssetLod.Lod0;
                look.Mesh = FindMesh(definition.MeshAssetId);
            }
            look.RetainedLod = (int)lod;
            CountLod(views, (int)lod);
            if (lod == UnitAssetLod.Lod0 && !wreck && definition.HasArticulatedTurret)
            {
                look.Turret = FindMesh(definition.TurretMeshAssetId!);
                look.TurretPivot = definition.TurretPivot;
            }
            if (UnitPresentationCatalog.ResolveStateAttachmentAssetId(instance.UnitFeature, lod) is { } state) look.Attachment = FindMesh(state);
        }
        else if (instance.BuildingFeature.IsSpecified)
        {
            var lod = instance.BuildingFeature.IsConstruction || instance.BuildingFeature.IsDestroyed ? BuildingAssetLod.Lod0
                : (BuildingAssetLod)ScreenSpaceLod.Select(diameter, previousLod, 150.0f, 45.0f, _lodDiameterScale);
            look.Building = BuildingPresentationCatalog.TryGet(instance.BuildingFeature.Building, out _);
            material = BuildingPresentationCatalog.ResolveMaterialAssetId(instance.BuildingFeature);
            look.Mesh = FindMesh(BuildingPresentationCatalog.ResolveMeshAssetId(instance.BuildingFeature, lod));
            if (look.Mesh < 0 && _runtimeAssets is not null && lod != BuildingAssetLod.Lod0)
            {
                lod = BuildingAssetLod.Lod0;
                look.Mesh = FindMesh(BuildingPresentationCatalog.ResolveMeshAssetId(instance.BuildingFeature, lod));
            }
            look.RetainedLod = (int)lod;
            CountLod(views, (int)lod);
            if (look.Building && BuildingPresentationCatalog.ResolveStateAttachmentAssetId(instance.BuildingFeature) is { } state)
                look.Attachment = FindMesh(state);
        }
        else if (instance.VfxFeature.IsSpecified)
        {
            VfxPresentationDefinition definition = VfxPresentationCatalog.Get(instance.VfxFeature.Kind);
            if (!VfxPresentationCatalog.ShouldRender(instance.VfxFeature.Kind, Vector3.Distance(_selectionFrame.CameraPosition, instance.Transform.Position)))
            {
                for (int view = 0; view < _viewCount; view++) if ((views & 1 << view) != 0) _views[view].Visible--;
                return false;
            }
            material = definition.MaterialAssetId;
            look.Mesh = FindMesh(definition.MeshAssetId);
            CountLod(views, 0);
        }
        else if (instance.ConveyorFeature.IsSpecified)
        {
            material = "material.infrastructure.directorate.conveyor";
            float distance = Vector3.Distance(_selectionFrame.CameraPosition, instance.Transform.Position);
            if (_runtimeAssets is not null) look.Mesh = FindMesh(ConveyorMesh(instance.ConveyorFeature, distance > 420 ? 2 : distance > 140 ? 1 : 0));
            CountLod(views, 0);
        }
        else if (instance.InfrastructureFeature.IsSpecified)
        {
            material = InfrastructurePresentationCatalog.ResolveMaterialAssetId(instance.InfrastructureFeature);
            look.Mesh = FindMesh(InfrastructurePresentationCatalog.ResolveMeshAssetId(instance.InfrastructureFeature));
            CountLod(views, 0);
        }
        else if (instance.WorldFeature.Kind == WorldPresentationKind.ResourceDeposit && ResourceDepositVariantCatalog.IsResource(instance.WorldFeature.Visual))
        {
            WorldAssetLod requested = SelectWorldLod(diameter, previousLod);
            ResourceDepositRenderDiagnostics observed = default;
            bool found = TryResolveResource(instance.WorldFeature, requested, ref observed, out look.Mesh, out material, out WorldAssetLod actual);
            AddResourceDiagnostics(views, observed);
            if (!found) return false;
            look.RetainedLod = requested == WorldAssetLod.Reduced ? 1 : 0;
            CountLod(firstViews, actual == WorldAssetLod.Reduced ? 1 : 0);
        }
        else if (instance.Decoration.IsSpecified && FindForest(instance.Decoration.MeshAssetId!) is { } forest)
        {
            ResolveForest(forest, instance.Decoration.Autumn, diameter, ref look);
            CountLod(views, look.ForestLevel);
            return look.Mesh >= 0;
        }
        else if (instance.Decoration.IsSpecified)
        {
            int lod = SelectDecorationLod(instance, diameter, previousLod);
            look.Mesh = FindMesh(DecorationMesh(instance.Decoration, lod));
            if (_runtimeAssets is not null && look.Mesh < 0) look.Mesh = FindMesh(instance.Decoration.MeshAssetId!);
            if (_runtimeAssets is not null && look.Mesh < 0) return false;
            look.RetainedLod = lod;
            CountLod(views, look.RetainedLod);
            material = look.Mesh >= 0 && MeshOf(look.Mesh).HasMaterial ? null : WorldPresentationCatalog.Get(instance.WorldFeature.Visual).MaterialAssetId;
        }
        else if (instance.WorldFeature.IsSpecified)
        {
            WorldPresentationDefinition definition = WorldPresentationCatalog.Get(instance.WorldFeature.Visual);
            material = definition.MaterialAssetId;
            WorldAssetLod lod = SelectWorldLod(diameter, previousLod);
            look.RetainedLod = lod == WorldAssetLod.Reduced ? 1 : 0;
            look.Mesh = FindMesh(lod == WorldAssetLod.Reduced ? definition.ReducedLodAssetId : definition.MeshAssetId);
            CountLod(firstViews, look.RetainedLod);
        }
        else CountLod(views, 0);

        if (look.Mesh >= 0 && !look.Building && instance.WorldFeature.Kind != WorldPresentationKind.ResourceDeposit && MeshOf(look.Mesh).HasMaterial)
            material = MeshOf(look.Mesh).MaterialId.Value;
        if (_runtimeAssets is not null && material is not null) look.Material = FindMaterial(material);
        return true;
    }

    private WorldAssetLod SelectWorldLod(float diameter, int previousLod) =>
        ScreenSpaceLod.Select(diameter, previousLod, 65.0f, 18.0f, _lodDiameterScale) > 0 ? WorldAssetLod.Reduced : WorldAssetLod.High;

    /// <summary>
    /// A building keeps its windows and gutters while a meter covers five pixels, whatever its size. A large block would
    /// otherwise draw all of them at a distance where nobody can see one.
    /// </summary>
    private int SelectDecorationLod(in RenderInstance instance, float diameter, int previousLod)
    {
        if (!instance.Decoration.IsSettlement) return SelectWorldLod(diameter, previousLod) == WorldAssetLod.Reduced ? 1 : 0;
        float meters = instance.Transform.Scale.Length();
        return ScreenSpaceLod.Select(diameter, previousLod, meters * 5, meters * 1.6f, _lodDiameterScale);
    }

    private void CountLod(int views, int lod)
    {
        for (int view = 0; view < _viewCount; view++)
        {
            if ((views & 1 << view) == 0) continue;
            if (lod == 0) _views[view].HighLod++; else _views[view].ReducedLod++;
            if (lod == 1) _views[view].Lod1++; else if (lod == 2) _views[view].Lod2++;
        }
    }

    private void AddResourceDiagnostics(int views, in ResourceDepositRenderDiagnostics added)
    {
        for (int view = 0; view < _viewCount; view++)
            if ((views & 1 << view) != 0) _views[view].Resources = _views[view].Resources.Plus(added);
    }

    private void AddParts(in RenderInstance instance, in Matrix4x4 transform, int mesh, in PartSource source)
    {
        MechanicalPartBinding[]? parts = mesh >= 0 && instance.MechanicalPose.IsSpecified && source.Motion > 0 ? MeshOf(mesh).MechanicalParts : null;
        if (parts is not { Length: > 0 }) { AddPart(transform, mesh, -1, source); return; }
        AddMovingParts(instance, transform, mesh, parts, source);
    }

    private void AddMovingParts(in RenderInstance instance, in Matrix4x4 transform, int mesh, MechanicalPartBinding[] parts, in PartSource source)
    {
        Matrix4x4[] transforms = _partTransforms;
        MechanicalTransforms.Compose(parts, instance, transform, transforms, source.Motion, MeshOf(mesh).Clip);
        for (int i = 0; i < parts.Length; i++)
            AddPart(Matrix4x4.CreateTranslation(parts[i].GeometryOffset) * transforms[i], mesh,
                parts[i].GeometryPartIndex >= 0 ? parts[i].GeometryPartIndex : i, source);
    }

    private void AddPart(in Matrix4x4 transform, int mesh, int geometryPart, in PartSource source)
    {
        var key = new PartGroupKey(mesh >= 0 ? _passMeshEntries[mesh].Index : -1, source.Material, geometryPart, source.Decal);
        ref int group = ref CollectionsMarshal.GetValueRefOrAddDefault(_partGroupLookup, key, out bool known);
        if (!known) { group = _partGroups.Count; _partGroups.Add(CreateGroup(mesh, geometryPart, source)); }
        bool skinned = source.SkinDetail >= 0 && mesh >= 0 && MeshOf(mesh).Skin is not null;
        _selectedParts.Add(new() { Root = source.Root, Group = group, Views = source.Views, Foreground = source.Foreground, Diameter = source.Diameter,
            SkinDetail = skinned ? source.SkinDetail : -1, Moving = source.Moves ? _movingParts.Count : -1 });
        if (source.Moves)
            _movingParts.Add(new(new(_partEntity.Entity, _partEntity.Identity, mesh >= 0 ? _passMeshEntries[mesh].Id : default, geometryPart,
                _movingParts.Count - _partEntity.First),
                _partSway.HasValue, _partSway ?? default));
        _partData.Add(CreateInstanceRenderData(transform, source.Color, source.Material >= 0,
            source.Material >= 0 ? MaterialOf(source.Material) : default, source.Light));
    }

    private PartGroup CreateGroup(int mesh, int geometryPart, in PartSource source)
    {
        RuntimeMeshBuffers buffers = mesh >= 0 ? MeshOf(mesh) : default;
        if (geometryPart >= 0)
            buffers = buffers with { FirstIndex = buffers.MechanicalParts![geometryPart].Part.FirstIndex, IndexCount = buffers.MechanicalParts[geometryPart].Part.IndexCount };
        RuntimeMaterialResources material = source.Material >= 0 ? MaterialOf(source.Material) : default;
        return new()
        {
            Key = new(mesh >= 0, mesh >= 0 ? _passMeshEntries[mesh].Id : default, source.Material >= 0, material.MaterialId, geometryPart,
                source.Decal ? InstanceBatchKind.Decal : InstanceBatchKind.World),
            Mesh = buffers, Material = material, Batch = -1, ForegroundBatch = -1
        };
    }

    private ref readonly RuntimeMeshBuffers MeshOf(int entry) => ref CollectionsMarshal.AsSpan(_passMeshEntries)[entry].Mesh;
    private ref readonly RuntimeMaterialResources MaterialOf(int entry) => ref CollectionsMarshal.AsSpan(_passMaterialEntries)[entry];

    /// <summary>Returns the entry of a usable mesh or -1. Every mesh is looked up once per selection.</summary>
    private int FindMesh(string id)
    {
        if (_runtimeAssets is null) return -1;
        if (_passMeshNames.TryGetValue(id, out int entry)) return entry;
        entry = FindMeshByName(id);
        RememberName(_passMeshNames, id, entry);
        return entry;
    }

    private int FindMeshByName(string id)
    {
        if (_passMeshes.TryGetValue(id, out int entry)) return entry;
        _meshResolutions++;
        entry = -1;
        if (_runtimeAssets!.TryGetMesh(id, out RuntimeMeshBuffers mesh, out AssetId resolved) && mesh.IsValid)
        {
            entry = _passMeshEntries.Count;
            if (!_passMeshIds.TryGetValue(resolved, out int index)) _passMeshIds.Add(resolved, index = _passMeshIds.Count);
            _passMeshEntries.Add(new() { Mesh = mesh, Id = resolved, Index = index });
        }
        _passMeshes.Add(id, entry);
        return entry;
    }

    /// <summary>Returns one entry per material, so that the entry can stand for the material when parts are grouped.</summary>
    private int FindMaterial(string id)
    {
        if (_passMaterialNames.TryGetValue(id, out int entry)) return entry;
        entry = FindMaterialByName(id);
        RememberName(_passMaterialNames, id, entry);
        return entry;
    }

    private int FindMaterialByName(string id)
    {
        if (_passMaterials.TryGetValue(id, out int entry)) return entry;
        _materialResolutions++;
        RuntimeMaterialResources material = _runtimeAssets!.ResolveMaterial(id);
        if (!_passMaterialIds.TryGetValue(material.MaterialId, out entry))
        {
            entry = _passMaterialEntries.Count;
            _passMaterialEntries.Add(material);
            _passMaterialIds.Add(material.MaterialId, entry);
        }
        _passMaterials.Add(id, entry);
        return entry;
    }

    // The catalogs hand out the same string objects again and again. Comparing references first saves hashing a long
    // name for every object. The limit covers names that are built anew each time.
    private readonly Dictionary<string, int> _passMeshNames = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _passMaterialNames = new(ReferenceEqualityComparer.Instance);
    private static void RememberName(Dictionary<string, int> names, string id, int entry)
    {
        if (names.Count < 1024) names.Add(id, entry);
    }

    // Conveyor names are put together from module, state and detail level. Building them for every object and frame would allocate.
    private readonly Dictionary<(ConveyorModule Module, string State, int Lod), string> _conveyorMeshes = [];
    private string ConveyorMesh(in ConveyorFeaturePresentationMetadata feature, int lod)
    {
        var key = (feature.Placement.Module, feature.State, lod);
        if (_conveyorMeshes.TryGetValue(key, out string? name)) return name;
        if (_conveyorMeshes.Count == 1024) _conveyorMeshes.Clear();
        name = feature.Mesh(lod);
        _conveyorMeshes.Add(key, name);
        return name;
    }

    private void ResetSelection()
    {
        // The payload is returned before a new frame uses it, so one huge frame does not keep its memory.
        if (_selectedParts.Capacity > MaximumRetainedScratchInstances) { _selectedParts.Release(); _partData.Release(); }
        _movingParts.Clear();
        _selectedParts.Clear(); _partData.Clear(); _partGroups.Clear(); _partGroupLookup.Clear(); _selectedLods.Clear();
        _passMeshNames.Clear(); _passMaterialNames.Clear(); _passForests.Clear();
        _passMeshes.Clear(); _passMeshEntries.Clear(); _passMeshIds.Clear();
        _passMaterials.Clear(); _passMaterialEntries.Clear(); _passMaterialIds.Clear();
        _resourceBindings.Clear();
        _meshResolutions = _materialResolutions = 0;
    }

    private void ReleaseSelection()
    {
        InvalidateSelection(); ResetSelection();
        _selectedParts.Release(); _partData.Release();
    }

    private readonly record struct SelectionInput(RenderWorld World, PresentationSnapshot? Current, PresentationSnapshot? Previous,
        RtsCamera Camera, CameraMatrices Matrices, int Width, int Height, float Alpha, double? PresentationSeconds,
        ParticleVfxRenderer? Particles, ulong ParticleRevision, ChunkDecorationSnapshot? Decorations, bool AnimateCollapses)
    {
        internal bool Matches(in SelectionInput other, bool compareParticles) =>
            ReferenceEquals(World, other.World) && ReferenceEquals(Current, other.Current) && ReferenceEquals(Previous, other.Previous) &&
            ReferenceEquals(Camera, other.Camera) && Matrices.ViewProjection == other.Matrices.ViewProjection && Matrices.View == other.Matrices.View &&
            Width == other.Width && Height == other.Height && Alpha.Equals(other.Alpha) && Nullable.Equals(PresentationSeconds, other.PresentationSeconds) &&
            ReferenceEquals(Decorations, other.Decorations) && AnimateCollapses == other.AnimateCollapses &&
            (!compareParticles || ReferenceEquals(Particles, other.Particles) && ParticleRevision == other.ParticleRevision);
    }

    private struct SelectionFrame
    {
        internal Vector3 CameraPosition;
        internal float SceneryShare, UnitScale;
        internal int MainViews, EffectRequests, FallbackEffects;
    }

    private struct SelectionView
    {
        internal Matrix4x4 ViewProjection;
        internal bool IsMain;
        internal float SmallestCaster;
        internal int Candidates, ClusterTests, RejectedClusters, ClusterCulled, BoundsTests, Visible, BatchedRoots,
            HighLod, ReducedLod, Lod1, Lod2, AnimatedVegetation, VisibleVegetation, SkippedDecals;
        internal ResourceDepositRenderDiagnostics Resources;
    }

    private struct SelectedLook
    {
        // Entries of the meshes and the material of this selection, or -1.
        internal int Mesh, Material, Turret, Attachment;
        internal Vector3 TurretPivot;
        internal int RetainedLod;
        internal bool Building;
        // Plants of the forest kit: the level that fades in or out next to the main one, and the simpler one for shadows.
        internal bool Forest;
        internal int ForestLevel, FadeMesh, ShadowMesh;
        internal float FadeShare;
    }

    private struct PartSource
    {
        internal int Root, Material;
        internal byte Views;
        internal bool Foreground, Decal, Moves;
        internal float Light, Motion, SkinDetail, Diameter;
        internal Vector4 Color;
    }

    // One drawn piece. Its transform and color are stored at the same position in _partData.
    private struct SelectedPart
    {
        internal int Root, Group;
        /// <summary>Position in the list of moving parts, or -1.</summary>
        internal int Moving;
        internal byte Views;
        internal bool Foreground;
        internal float SkinDetail;
        /// <summary>Size of the whole object on the screen, in pixels.</summary>
        internal float Diameter;
    }

    private struct SelectedMesh
    {
        internal RuntimeMeshBuffers Mesh;
        internal AssetId Id;
        internal int Index;
    }

    private struct PartGroup
    {
        internal InstanceBatchKey Key;
        internal RuntimeMeshBuffers Mesh;
        internal RuntimeMaterialResources Material;
        internal int Batch, ForegroundBatch;
    }

    private readonly record struct PartGroupKey(int Mesh, int Material, int Part, bool Decal);
    private readonly record struct SelectedLod((EntityId Entity, uint Identity) Object, int Lod);
}
