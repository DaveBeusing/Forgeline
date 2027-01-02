using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation.RenderSubmission;
using ForgeLine.Presentation.WorldSelection;
using ForgeLine.Presentation.WorldTables;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class SimpleInstanceRenderer
{
    /// <summary>Memory of one worker that a block needs only while it runs.</summary>
    private sealed class SelectionScratch
    {
        internal readonly Matrix4x4[] PartTransforms = new Matrix4x4[MechanicalMeshValidation.MaximumParts];
        internal readonly Matrix4x4[] PartPlaces = new Matrix4x4[MechanicalMeshValidation.MaximumParts];
        // The catalogs hand out the same string objects again and again. Comparing references first saves hashing a long
        // name for every object. The limit covers names that are built anew each time.
        private readonly Dictionary<string, int> _meshes = new(ReferenceEqualityComparer.Instance), _materials = new(ReferenceEqualityComparer.Instance);
        private long _selection = -1;

        internal void Begin(long selection)
        {
            if (_selection == selection) return;
            _selection = selection; _meshes.Clear(); _materials.Clear();
        }

        internal bool TryFind(SelectionTable<string, int> table, bool mesh, string name, out int entry)
        {
            Dictionary<string, int> known = mesh ? _meshes : _materials;
            if (known.TryGetValue(name, out entry)) return true;
            if (!table.TryGet(name, out entry)) return false;
            if (known.Count < 1024) known.Add(name, entry);
            return true;
        }
    }

    // A name or a deposit that nobody has looked up yet in this selection.
    private readonly record struct MissingEntry(string? Mesh, string? Material, (WorldVisualId Visual, ResourceDepositVariantSelection Variant) Resource);

    // What a block draws with the same mesh and material.
    private struct BlockGroup
    {
        internal PartGroupKey Key;
        internal int Mesh, Group;
        /// <summary>The largest object with this group on the screen, in pixels.</summary>
        internal float Largest;
    }

    /// <summary>
    /// Selects a fixed range of objects and keeps the result for itself. The result depends only on the range, never on
    /// the worker or on other blocks, so joining the blocks in their order gives the same lists with any number of workers.
    /// </summary>
    private sealed partial class SelectionBlock(SimpleInstanceRenderer owner)
    {
        private SimpleInstanceRenderer Owner => owner;
        /// <summary>One page of prepared roots, so that no two blocks touch the same page.</summary>
        internal const int Roots = SubmissionFrameCache.PageSize;
        internal int Page;
        internal readonly PooledSubmissionList<SelectedPart> Parts = new();
        internal readonly PooledSubmissionList<InstanceRenderData> Data = new();
        /// <summary>The same parts as the tables in graphics memory keep them.</summary>
        internal readonly PooledSubmissionList<PartRecord> Records = new();
        /// <summary>Numbers of the parts in those tables.</summary>
        internal readonly PooledSubmissionList<int> Places = new();
        internal readonly List<int> ChangedPlaces = [];
        /// <summary>Objects with parts. The parts of an object stand together.</summary>
        internal readonly List<(int Root, int Parts)> Objects = [];
        internal readonly List<BlockGroup> Groups = [];
        internal readonly List<SelectedLod> Lods = [];
        /// <summary>Instances that the graphics card has to leave out in this picture.</summary>
        internal readonly List<(int Instance, LevelFade Fade)> Claimed = [];
        internal readonly List<MissingEntry> Missing = [];
        /// <summary>Parts that the render thread looks at itself: units and effects for highlights, and posed soldiers.</summary>
        internal readonly List<int> Special = [];
        internal readonly SelectionCounts[] Counts = new SelectionCounts[SpatialSubmissionIndex.MaximumViews];
        /// <summary>Number and first position of the parts per group and view, separately for the foreground.</summary>
        internal PartRange[] Ranges = [];
        /// <summary>Where the parts of a group go in the instance buffer of the current view.</summary>
        internal int[] Targets = [];
        internal int Interpolations, Hits, EffectRequests, FallbackEffects;
        /// <summary>Effects of all blocks before this one. They share one limit.</summary>
        internal int EffectStart, FallbackStart;
        internal bool Incomplete;
        private readonly Dictionary<PartGroupKey, int> _groupLookup = [];
        private SelectionScratch _scratch = null!;
        /// <summary>Parts that can move by themselves, for the motion of the picture.</summary>
        internal readonly List<MovingPart> Moving = [];
        // How the plant whose parts are being added stood in the last picture.
        private Matrix4x4? _partSway;
        private bool _unresolved;
        // Level of the look that is being described for the graphics card, or -1.
        private int _describedLevel = -1;
        private int _forcedLevel = -1;
        private float _opacity = 1;

        internal int RangeIndex(int group, int view, bool foreground) => (group * owner._viewCount + view) * 2 + (foreground ? 1 : 0);

        internal bool IsDecal(int group) => Groups[group].Key.Decal;

        internal void Run(SelectionScratch scratch)
        {
            // Every time, because the helpers may have left nothing for this thread until now.
            scratch.Begin(owner.Selections);
            _scratch = scratch;
            Clear();
            Hits = Interpolations = EffectRequests = FallbackEffects = 0;
            SelectionInput input = owner._selectionInput;
            int first = Page * Roots, end = Math.Min(first + Roots, input.World.InstanceCount), allViews = (1 << owner._viewCount) - 1;
            if (!owner._clusterCulling)
                for (int index = first; index < end; index++) Visit(input, index, allViews);
            else
                for (int word = first / 64; word < (end + 63) / 64; word++)
                    for (ulong remaining = owner._spatialVisibility.CandidateWord(word); remaining != 0; remaining &= remaining - 1)
                    {
                        int index = word * 64 + BitOperations.TrailingZeroCount(remaining);
                        Visit(input, index, owner._viewCount > 1 ? owner._spatialVisibility.CandidateViews(index) : allViews);
                    }
        }

        internal void Clear()
        {
            Parts.Clear(); Data.Clear(); Records.Clear(); Places.Clear(); ChangedPlaces.Clear(); Objects.Clear(); Groups.Clear(); Claimed.Clear(); Lods.Clear(); Missing.Clear(); Special.Clear(); Moving.Clear(); _groupLookup.Clear();
            Array.Clear(Counts);
            Incomplete = _unresolved = false;
        }

        internal void Release() { Clear(); Parts.Release(); Data.Release(); Records.Release(); Places.Release(); Moving.TrimExcess(); }

        private void Visit(in SelectionInput input, int index, int views)
        {
            for (int view = 0; view < owner._viewCount; view++) if ((views & 1 << view) != 0) Counts[view].Candidates++;
            SelectRoot(input, index, views);
        }

        private void SelectRoot(in SelectionInput input, int index, int views)
        {
            int firstPart = Parts.Count;
            SelectPieces(input, index, views);
            if (Parts.Count > firstPart) Objects.Add((index, Parts.Count - firstPart));
        }

        private void SelectPieces(in SelectionInput input, int index, int views)
        {
            ref readonly PreparedRoot root = ref owner._preparedRoots.Get(input.World, index, ref Interpolations, ref Hits);
            if (owner._cardSelects && !ClaimFromCard(input, root.Instance, index)) return;
            int visible = 0, batched = 0;
            if (owner._runtimeAssets is null || root.Instance.ResourceField is not { } field)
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

        /// <summary>True if the processor draws this object. The graphics card then has to leave it out.</summary>
        private bool ClaimFromCard(in SelectionInput input, in RenderInstance instance, int index)
        {
            ObjectSelection objects = owner._cardObjects!;
            ObjectKind kind = objects.KindOf(owner._tables.SlotOf(index));
            if (kind != ObjectKind.Near) return kind == ObjectKind.Processor;
            if (!objects.IsNear(instance, DiameterOf(input, instance))) return false;
            Claimed.Add((index, default));
            return true;
        }

        /// <summary>Adds the parts that a detail level of this object shows when nothing about it moves.</summary>
        internal bool Describe(in RenderInstance instance, SelectionScratch scratch, int level, float diameter)
        {
            scratch.Begin(owner.Selections);
            _scratch = scratch;
            Clear();
            _describedLevel = level;
            int batched = 0;
            bool drawn = Assemble(owner._selectionInput, instance, instance.Transform.ToMatrix(), 0, 1, 1, false, diameter, 1, null, null, ref batched);
            _describedLevel = -1;
            return drawn;
        }

        private static float DiameterOf(in SelectionInput input, in RenderInstance instance) => ScreenSpaceLod.ProjectedDiameter(
            instance.Transform.Position, PresentationBounds.ResolveLocalHalfExtents(instance).Length(), input.Matrices, input.Height);

        private void SelectInstance(in SelectionInput input, in RenderInstance instance, in AxisAlignedBounds bounds, in Matrix4x4 baseTransform,
            int rootIndex, int views, bool fieldPiece, ref int rootVisible, ref int rootBatched)
        {
            ref readonly SelectionFrame frame = ref owner._selectionFrame;
            if (instance.BuildingFeature.IsCollapsing && !input.AnimateCollapses) return;
            bool effect = instance.VfxFeature.IsSpecified, decal = instance.DecalFeature.IsSpecified;
            if ((views & ~frame.MainViews) != 0 && (effect || decal || instance.WorldFeature.Kind == WorldPresentationKind.Decal ||
                !instance.InfrastructureFeature.CastsShadow || owner._decorationPass && !ChunkDecorationChunk.CastsShadow(instance)))
                views &= frame.MainViews;
            if (views == 0 || (instance.Visibility & RenderVisibilityMask.World) == 0 || !owner._vegetation.Includes(instance, frame.CameraPosition) ||
                !instance.Mesh.IsValid || !instance.Material.IsValid) return;
            bool unit = instance.UnitFeature.IsSpecified;
            float sceneryScale = unit ? 1 : VegetationRenderSettings.OverviewScale(instance, frame.SceneryShare);
            if (sceneryScale <= 0 || unit && frame.UnitShare <= 0) return;

            if (effect && EffectStart + ++EffectRequests > PresentationExtractor.MaximumSnapshotEffects) return;
            if (instance.WorldFeature.Kind == WorldPresentationKind.ResourceDeposit && !ValidResourceTransform(instance.Transform))
            {
                AddResourceDiagnostics(views, new ResourceDepositRenderDiagnostics() with { InvalidTransforms = 1 });
                return;
            }
            if ((views & frame.MainViews) != 0 && input.Particles?.Replaces(instance) == true && (views &= ~frame.MainViews) == 0) return;
            if (effect && FallbackStart + ++FallbackEffects > (input.Particles?.MaximumMeshFallbackEffects ?? 128)) return;

            bool finite = Finite(bounds.Minimum) && Finite(bounds.Maximum), vegetation = instance.WorldFeature.Kind == WorldPresentationKind.Vegetation;
            for (int view = 0; view < owner._viewCount; view++)
            {
                int bit = 1 << view;
                if ((views & bit) == 0) continue;
                Counts[view].BoundsTests++;
                if (finite && (!owner._viewFrusta[view].Intersects(bounds) || !owner._views[view].IsMain && !owner.CastsInto(view, bounds))) { views &= ~bit; continue; }
                if ((rootVisible & bit) == 0) Counts[view].Visible++;
                if (vegetation) Counts[view].VisibleVegetation++;
            }
            if (views == 0) return;
            int firstViews = views & ~rootVisible;
            rootVisible |= views;

            float diameter = DiameterOf(input, instance);
            var lodKey = (instance.Entity, instance.DebugIdentity);
            bool lodIdentity = instance.Entity.IsValid || instance.DebugIdentity != 0;
            LevelFade? past = lodIdentity && owner._activeLodHistory!.Current.TryGetValue(lodKey, out LevelFade retained) ? retained : null;
            if (past is null && owner._earlierCardView is { } seen && Claimed.Count > 0 && Claimed[^1].Instance == rootIndex && seen.Frustum.Intersects(bounds))
            {
                // Until now the graphics card has drawn it, which only does so below the size at which parts move.
                float before = ScreenSpaceLod.ProjectedDiameter(instance.Transform.Position, PresentationBounds.ResolveLocalHalfExtents(instance).Length(), seen.Matrices, input.Height);
                int level = unit ? SkinPresentationBounds.SelectLod(instance, before, 1, owner._lodDiameterScale) : ScreenSpaceLod.Select(before, 1, 150, 45, owner._lodDiameterScale);
                past = new(level, level, 0);
            }
            Assemble(input, instance, baseTransform, rootIndex, views, firstViews, fieldPiece, diameter, sceneryScale, lodIdentity ? lodKey : null, past, ref rootBatched);
        }

        /// <summary>Adds one of the two levels between which an object changes.</summary>
        private void Blend(in SelectionInput input, in RenderInstance instance, in Matrix4x4 baseTransform, int rootIndex, int views, bool fieldPiece,
            float diameter, float sceneryScale, int level, float opacity, ref int rootBatched)
        {
            (_forcedLevel, _opacity) = (level, opacity);
            Assemble(input, instance, baseTransform, rootIndex, views, 0, fieldPiece, diameter, sceneryScale, null, null, ref rootBatched);
            if (_unresolved) { Incomplete = true; _unresolved = false; }
            (_forcedLevel, _opacity) = (-1, 1);
        }

        /// <summary>Chooses the meshes for a size on the screen and adds the parts of the object.</summary>
        private bool Assemble(in SelectionInput input, in RenderInstance instance, in Matrix4x4 baseTransform, int rootIndex, int views, int firstViews,
            bool fieldPiece, float diameter, float sceneryScale, (EntityId Entity, uint Identity)? lodKey, LevelFade? past, ref int rootBatched)
        {
            ref readonly SelectionFrame frame = ref owner._selectionFrame;
            bool effect = instance.VfxFeature.IsSpecified, decal = instance.DecalFeature.IsSpecified, unit = instance.UnitFeature.IsSpecified;
            SelectedLook look = default;
            look.Mesh = look.Material = look.Attachment = look.Nets = look.TrenchStart = look.TrenchEnd = look.Turret = look.FadeMesh = look.ShadowMesh = -1;
            look.RetainedLod = -1;
            bool drawn = ResolveLook(input, instance, diameter, past?.Level ?? 0, views, firstViews, ref look);
            float skinDetail = instance.MechanicalPose.Infantry.IsSpecified ? MechanicalDetailWeight(diameter, SkinPresentationBounds.PosedPixels, owner._lodDiameterScale) : -1;
            LevelFade fade = default;
            // Without fades, level 0 is also the answer for an object that is not listed. The graphics card may show squads that stand
            // still, and keeps their level for itself. They always have the lowest one, so the next choice starts anew on every path.
            if ((look.RetainedLod > 0 || look.RetainedLod == 0 && owner._fadeClock != 0) && skinDetail != 0 && lodKey is { } key && (views & frame.MainViews) != 0)
            {
                fade = owner._fadeClock != 0 && past is { } known ? known.Next(look.RetainedLod, owner._fadeClock) : new(look.RetainedLod, look.RetainedLod, 0);
                Lods.Add(new(key, fade));
                // The graphics card goes on from the same level when it takes the object back.
                if (Claimed.Count > 0 && Claimed[^1].Instance == rootIndex) Claimed[^1] = (rootIndex, fade);
            }
            if (_unresolved) { Incomplete = true; _unresolved = false; return false; }
            if (!drawn) return false;
            if (fade.From != fade.Level)
            {
                float share = fade.ShareAt(owner._fadeClock);
                int shadows = views & ~frame.MainViews;
                if (shadows != 0) Blend(input, instance, baseTransform, rootIndex, shadows, fieldPiece, diameter, sceneryScale, fade.Level, 1, ref rootBatched);
                Blend(input, instance, baseTransform, rootIndex, views & frame.MainViews, fieldPiece, diameter, sceneryScale, fade.Level, LevelFade.Coming(share), ref rootBatched);
                Blend(input, instance, baseTransform, rootIndex, views & frame.MainViews, fieldPiece, diameter, sceneryScale, fade.From, LevelFade.Going(share), ref rootBatched);
                return true;
            }

            if (look.NextLevel > 0)
            {
                int visible = views & frame.MainViews, shadows = views & ~frame.MainViews, level = look.NextLevel - 1;
                if (shadows != 0) Blend(input, instance, baseTransform, rootIndex, shadows, fieldPiece, diameter, sceneryScale, level, 1, ref rootBatched);
                if (visible == 0) return true;
                Blend(input, instance, baseTransform, rootIndex, visible, fieldPiece, diameter, sceneryScale, level, LevelFade.Coming(1 - look.FadeShare), ref rootBatched);
                Blend(input, instance, baseTransform, rootIndex, visible, fieldPiece, diameter, sceneryScale, level + 1, LevelFade.Going(1 - look.FadeShare), ref rootBatched);
                return true;
            }

            bool textured = look.Material >= 0 && (look.Mesh < 0 || owner.MeshOf(look.Mesh).SupportsTexturedMaterial);
            if (decal && (look.Mesh < 0 || !textured || owner.MaterialOf(look.Material).UsesDevelopmentFallback || !float.IsFinite(instance.DecalFeature.Opacity)))
            {
                for (int view = 0; view < owner._viewCount; view++) if ((views & 1 << view) != 0) Counts[view].SkippedDecals++;
                return false;
            }

            Vector4 color = ResolveColor(instance, look.Material >= 0 ? owner.MaterialOf(look.Material).BaseColorFactor : null);
            if (decal) color.W *= Math.Clamp(instance.DecalFeature.Opacity, 0, .65f);
            else if (_opacity != 1) color.W = _opacity;
            else if (unit && frame.UnitShare < 1 && _describedLevel < 0) color.W = LevelFade.Coming(frame.UnitShare);
            Matrix4x4 transform = baseTransform;
            // Effects and the pieces of a deposit have places of their own, all others sit on their object.
            bool free = fieldPiece || effect;
            Matrix4x4 place = free ? baseTransform : Matrix4x4.Identity;
            bool motionDrawn = owner._motionPipeline is not null && (views & frame.MainViews) != 0;
            bool moves = motionDrawn && !decal && instance.Entity.IsValid &&
                (unit || effect || instance.BuildingFeature.IsSpecified || instance.MechanicalPose.IsSpecified || instance.Decoration.HasTransformMotion);
            Matrix4x4? swayed = null;
            if (input.PresentationSeconds is { } seconds && VegetationVisualMotion.Applies(instance))
            {
                // Remember every shown wind part, including its first and paused pictures, for retained GPU motion.
                moves |= motionDrawn;
                transform = VegetationVisualMotion.Transform(instance, diameter, seconds);
                if (motionDrawn && owner._motionSeconds is { } earlier)
                    swayed = VegetationVisualMotion.Transform(instance, diameter, earlier);
                if (diameter > 18 && _forcedLevel < 0)
                    for (int view = 0; view < owner._viewCount; view++) if ((views & 1 << view) != 0) Counts[view].AnimatedVegetation++;
            }
            if (instance.Decoration.IsCrop)
            {
                Matrix4x4 height = Matrix4x4.CreateScale(1, owner.DecorationSettings.GroundCover.CropHeight(Vector3.Distance(instance.Transform.Position, frame.CameraPosition)), 1);
                transform = height * transform; place = height * place;
                if (swayed is { } plant) swayed = height * plant;
            }
            if (sceneryScale < 1)
            {
                transform = Matrix4x4.CreateScale(sceneryScale) * transform; place = Matrix4x4.CreateScale(sceneryScale) * place;
                swayed = swayed is { } plant ? Matrix4x4.CreateScale(sceneryScale) * plant : null;
            }
            if (instance.Decoration.IsSpecified)
            {
                Matrix4x4 normalization = owner.DecorationNormalization(instance.Decoration, look.Mesh >= 0 ? owner._passMeshEntries[look.Mesh].Id : default);
                transform = normalization * transform; place = normalization * place;
                if (swayed is { } plant) swayed = normalization * plant;
                color *= new Vector4(instance.Decoration.Tint, instance.Decoration.Tint, instance.Decoration.Tint, 1);
            }
            bool infrastructure = instance.InfrastructureFeature.IsSpecified;
            if (infrastructure)
            {
                Matrix4x4 lift = InfrastructurePresentationCatalog.Lift(instance.InfrastructureFeature);
                transform = lift * transform; place = lift * place;
            }

            if (instance.MechanicalPose.Vehicle.IsSpecified)
            {
                // Everything hangs on the hull. Wheels and tracks find their way back to the ground in MechanicalTransforms.
                Matrix4x4 hull = instance.MechanicalPose.Vehicle.Hull(Vector3.Abs(instance.Transform.Scale));
                transform = hull * transform; place = hull * place;
            }

            if (instance.MechanicalPose.Aircraft.IsSpecified)
            {
                Matrix4x4 hull = instance.MechanicalPose.Aircraft.Hull(Vector3.Abs(instance.Transform.Scale), instance.Transform.Rotation);
                transform = hull * transform; place = hull * place;
            }

            float motion = MechanicalDetailWeight(diameter, look.Building ? 150 : 90, owner._lodDiameterScale);
            _partSway = swayed;
            var part = new PartSource
            {
                Moves = moves || swayed.HasValue && swayed.Value != transform,
                Root = rootIndex, FreePlace = free, Views = (byte)views, Foreground = unit || effect,
                Decal = textured && (decal || instance.WorldFeature.Kind == WorldPresentationKind.Decal),
                Material = textured ? look.Material : -1, Color = color, Motion = motion, Diameter = diameter,
                Team = owner._highlights.TeamOf(instance) + TeamSteps * MathF.Round(WearOf(instance) * WearSteps), Height = HeightOf(instance),
                // The shader has to know the units, even without a light for them: snow slides off, and no mark of the ground lies on them.
                Light = unit && instance.UnitFeature.Look != UnitPresentationDamageState.Wreck ? MathF.Max(owner._lighting.UnitLight, owner._lighting.Snow > 0 || owner._marks ? .001f : 0) :
                    effect && owner._marks ? .001f :
                    infrastructure && !instance.InfrastructureFeature.CastsShadow ? GroundLit : instance.Decoration is { StableId: not 0, IsField: false } ? OldThing : 0,
                SkinDetail = skinDetail
            };
            if (look.Forest) AddForest(transform, place, look, part, frame.MainViews);
            else if (look.TrenchStart >= 0 && look.TrenchEnd >= 0)
            {
                Matrix4x4 start = instance.BuildingFeature.Joints.Half(0).Place, end = instance.BuildingFeature.Joints.Half(1).Place;
                AddPart(start * transform, start * place, look.TrenchStart, -1, part);
                AddPart(end * transform, end * place, look.TrenchEnd, -1, part);
            }
            else AddParts(instance, transform, place, look.Mesh, part);
            if (look.Nets >= 0) AddPart(transform, place, look.Nets, -1, part with { Foreground = false, Decal = false, SkinDetail = -1 });
            if (look.Turret >= 0)
            {
                Matrix4x4 hinge = CreateHinge(transform, look.TurretPivot, instance.UnitFeature.AimYawRadians * motion);
                AddParts(instance, hinge * transform, hinge * place, look.Turret, part);
            }
            if (look.Attachment >= 0)
            {
                if (look.Building) AddPart(transform, place, look.Attachment, -1, part with { Foreground = false, Decal = false, SkinDetail = -1 });
                else AddParts(instance, transform, place, look.Attachment, part);
            }
            for (int view = 0; view < owner._viewCount; view++)
                if ((views & ~rootBatched & 1 << view) != 0) Counts[view].BatchedRoots++;
            rootBatched |= views;
            return true;
        }

        /// <summary>Chooses detail level, meshes and material. Returns false if the object has no picture at this moment.</summary>
        private bool ResolveLook(in SelectionInput input, in RenderInstance instance, float diameter, int previousLod, int views, int firstViews,
            ref SelectedLook look)
        {
            string? material = null;
            if (instance.UnitFeature.IsSpecified)
            {
                var lod = (UnitAssetLod)Level(SkinPresentationBounds.SelectLod(instance, diameter, previousLod, owner._lodDiameterScale));
                UnitPresentationDefinition definition = UnitPresentationCatalog.Get(instance.UnitFeature.Unit);
                material = definition.MaterialAssetId;
                bool wreck = instance.UnitFeature is { IsWreck: true, IsFalling: false };
                look.Mesh = FindMesh(wreck && !SkinPresentationBounds.ShowsDeath(instance, diameter, owner._lodDiameterScale)
                    ? UnitPresentationCatalog.ResolveWreckAssetId(instance.UnitFeature, lod) : definition.GetMeshAssetId(lod));
                if (look.Mesh < 0 && !_unresolved && owner._runtimeAssets is not null && lod != UnitAssetLod.Lod0 && !wreck)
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
                    : (BuildingAssetLod)Level(ScreenSpaceLod.Select(diameter, previousLod, 150.0f, 45.0f, owner._lodDiameterScale));
                look.Building = BuildingPresentationCatalog.TryGet(instance.BuildingFeature.Building, out _);
                material = BuildingPresentationCatalog.ResolveMaterialAssetId(instance.BuildingFeature);
                look.Mesh = FindMesh(BuildingPresentationCatalog.ResolveMeshAssetId(instance.BuildingFeature, lod));
                if (look.Mesh < 0 && !_unresolved && owner._runtimeAssets is not null && lod != BuildingAssetLod.Lod0)
                {
                    lod = BuildingAssetLod.Lod0;
                    look.Mesh = FindMesh(BuildingPresentationCatalog.ResolveMeshAssetId(instance.BuildingFeature, lod));
                }
                look.RetainedLod = (int)lod;
                CountLod(views, (int)lod);
                if (look.Building && BuildingPresentationCatalog.ResolveStateAttachmentAssetId(instance.BuildingFeature) is { } state)
                    look.Attachment = FindMesh(state);
                if (BuildingPresentationCatalog.ResolveNetsAssetId(instance.BuildingFeature) is { } nets) look.Nets = FindMesh(nets);
                if (instance.BuildingFeature.Joints.IsSpecified && owner._runtimeAssets is not null)
                {
                    look.TrenchStart = FindMesh(TrenchJoints.MeshAssetId(instance.BuildingFeature.Joints.Half(0).Piece, (int)lod));
                    look.TrenchEnd = FindMesh(TrenchJoints.MeshAssetId(instance.BuildingFeature.Joints.Half(1).Piece, (int)lod));
                }
            }
            else if (instance.VfxFeature.IsSpecified)
            {
                VfxPresentationDefinition definition = VfxPresentationCatalog.Get(instance.VfxFeature.Kind);
                if (!VfxPresentationCatalog.ShouldRender(instance.VfxFeature.Kind, Vector3.Distance(owner._selectionFrame.CameraPosition, instance.Transform.Position)))
                {
                    for (int view = 0; view < owner._viewCount; view++) if ((views & 1 << view) != 0) Counts[view].Visible--;
                    return false;
                }
                material = definition.MaterialAssetId;
                look.Mesh = FindMesh(definition.MeshAssetId);
                CountLod(views, 0);
            }
            else if (instance.ConveyorFeature.IsSpecified)
            {
                material = "material.infrastructure.directorate.conveyor";
                float distance = Vector3.Distance(owner._selectionFrame.CameraPosition, instance.Transform.Position);
                int lod = _describedLevel >= 0 ? _describedLevel : distance > FarConveyor ? 2 : distance > NearConveyor ? 1 : 0;
                if (owner._runtimeAssets is not null) look.Mesh = FindMesh(owner.ConveyorMesh(instance.ConveyorFeature, lod));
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
                if (_unresolved) return false;
                AddResourceDiagnostics(views, observed);
                if (!found) return false;
                look.RetainedLod = requested == WorldAssetLod.Reduced ? 1 : 0;
                CountLod(firstViews, actual == WorldAssetLod.Reduced ? 1 : 0);
            }
            else if (instance.Decoration.IsSpecified && owner._runtimeAssets is not null && ForestCatalog.Find(instance.Decoration.MeshAssetId) is not null)
            {
                return ResolveForest(instance.Decoration, diameter, views, ref look);
            }
            else if (instance.Decoration.IsSpecified)
            {
                (int natural, float next) = owner.SelectDecorationLod(instance, diameter);
                int lod = Level(natural);
                look.Mesh = FindMesh(owner.DecorationMesh(instance.Decoration, lod));
                if (_unresolved) return false;
                if (owner._runtimeAssets is not null && look.Mesh < 0) look.Mesh = FindMesh(instance.Decoration.MeshAssetId!);
                if (owner._runtimeAssets is not null && look.Mesh < 0) return false;
                if (next > 0 && _forcedLevel < 0 && look.Mesh >= 0)
                {
                    int following = FindMesh(owner.DecorationMesh(instance.Decoration, lod + 1));
                    if (following >= 0 && following != look.Mesh) (look.NextLevel, look.FadeShare) = (lod + 1, next);
                }
                CountLod(views, lod);
                material = look.Mesh >= 0 && owner.MeshOf(look.Mesh).HasMaterial ? null : WorldPresentationCatalog.Get(instance.WorldFeature.Visual).MaterialAssetId;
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

            if (look.Mesh >= 0 && !look.Building && instance.WorldFeature.Kind != WorldPresentationKind.ResourceDeposit && owner.MeshOf(look.Mesh).HasMaterial)
                material = owner.MeshOf(look.Mesh).MaterialId.Value;
            if (owner._runtimeAssets is not null && material is not null) look.Material = FindMaterial(UnitCamouflageMaterials.Resolve(material, owner.Camouflage));
            return true;
        }

        private WorldAssetLod SelectWorldLod(float diameter, int previousLod) =>
            Level(ScreenSpaceLod.Select(diameter, previousLod, 65.0f, 18.0f, owner._lodDiameterScale)) > 0 ? WorldAssetLod.Reduced : WorldAssetLod.High;

        /// <summary>While an object changes its level, both are drawn and neither depends on the size.</summary>
        private int Level(int natural) => _forcedLevel >= 0 ? _forcedLevel : natural;

        private void CountLod(int views, int lod)
        {
            if (_forcedLevel >= 0) return;
            for (int view = 0; view < owner._viewCount; view++)
            {
                if ((views & 1 << view) == 0) continue;
                if (lod == 0) Counts[view].HighLod++; else Counts[view].ReducedLod++;
                if (lod == 1) Counts[view].Lod1++; else if (lod == 2) Counts[view].Lod2++;
            }
        }

        private void AddResourceDiagnostics(int views, in ResourceDepositRenderDiagnostics added)
        {
            if (_forcedLevel >= 0) return;
            for (int view = 0; view < owner._viewCount; view++)
                if ((views & 1 << view) != 0) Counts[view].Resources = Counts[view].Resources.Plus(added);
        }

        private void AddParts(in RenderInstance instance, in Matrix4x4 transform, in Matrix4x4 place, int mesh, in PartSource source)
        {
            MechanicalPartBinding[]? parts = mesh >= 0 && instance.MechanicalPose.IsSpecified && source.Motion > 0 ? owner.MeshOf(mesh).MechanicalParts : null;
            if (parts is not { Length: > 0 }) { AddPart(transform, place, mesh, -1, source); return; }
            AddMovingParts(instance, transform, place, mesh, parts, source);
        }

        private void AddMovingParts(in RenderInstance instance, in Matrix4x4 transform, in Matrix4x4 place, int mesh, MechanicalPartBinding[] parts, in PartSource source)
        {
            Matrix4x4[] transforms = _scratch.PartTransforms, places = _scratch.PartPlaces;
            MechanicalTransforms.Compose(parts, instance, transform, transforms, place, places, source.Motion, owner.MeshOf(mesh).Clip);
            // The body and everything that is fixed to it have a number of their own behind the parts.
            bool fitted = !owner.MovingFittings && owner.MeshOf(mesh).FittedBody > 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (fitted && MechanicalGeometryBatching.IsFitting(parts[i])) continue;
                if (fitted && i == 0) { AddPart(transforms[0], places[0], mesh, parts.Length, source); continue; }
                Matrix4x4 offset = Matrix4x4.CreateTranslation(parts[i].GeometryOffset);
                if (parts[i].Part.Motion == MechanicalMotionKind.Rotor)
                {
                    // Shadows come from the blades at every speed. The disc of a fast rotor belongs to the effects.
                    float covers = MechanicalTransforms.Coverage(parts[i].Part.Motion, instance.MechanicalPose);
                    int main = owner._selectionFrame.MainViews, views = (covers > .02f ? source.Views & main : 0) | (source.Views & ~main);
                    if (views != 0) AddPart(offset * transforms[i], offset * places[i], mesh, parts[i].GeometryPartIndex >= 0 ? parts[i].GeometryPartIndex : i,
                        source with { Views = (byte)views, Color = source.Color with { W = LevelFade.Covering(source.Color.W, covers) } });
                    continue;
                }
                AddPart(offset * transforms[i], offset * places[i], mesh, parts[i].GeometryPartIndex >= 0 ? parts[i].GeometryPartIndex : i, source);
            }
        }

        private void AddPart(in Matrix4x4 transform, in Matrix4x4 place, int mesh, int geometryPart, in PartSource source)
        {
            var key = new PartGroupKey(mesh >= 0 ? owner._passMeshEntries[mesh].Index : -1, source.Material, geometryPart, source.Decal);
            ref int group = ref CollectionsMarshal.GetValueRefOrAddDefault(_groupLookup, key, out bool known);
            if (!known) { group = Groups.Count; Groups.Add(new() { Key = key, Mesh = mesh, Group = -1 }); GrowRanges(); }
            bool skinned = source.SkinDetail >= 0 && mesh >= 0 && owner.MeshOf(mesh).Skin is not null;
            if (mesh >= 0 && owner._streams)
            {
                ref float largest = ref CollectionsMarshal.AsSpan(Groups)[group].Largest;
                largest = MathF.Max(largest, (source.Views & owner._selectionFrame.MainViews) != 0 ? source.Diameter : source.Diameter * UnseenShare);
            }
            int position = Parts.Count;
            Parts.Add(new() { Root = source.Root, Group = group, Views = source.Views, Foreground = source.Foreground, Diameter = source.Diameter,
                SkinDetail = skinned ? source.SkinDetail : -1, Moving = source.Moves ? Moving.Count : -1 });
            if (source.Moves)
                Moving.Add(new(mesh >= 0 ? owner._passMeshEntries[mesh].Id : default, geometryPart, _partSway.HasValue, _partSway ?? default));
            int material = source.Material >= 0 ? owner.MaterialOf(source.Material).TableIndex : 0;
            float foot = source.Height > 0 ? PackedFoot(place.M42 + .5f) : 0, team = source.Team + foot;
            Data.Add(CreateInstanceRenderData(transform, source.Color, material, source.Light, team, foot > 0 ? source.Height : 0));
            Records.Add(PartRecord.Create(place, source.Color, material, source.Light, team, onObject: !source.FreePlace));
            if (skinned || source.Foreground) Special.Add(position);
            if (skinned) return;
            bool foreground = source.Foreground && !source.Decal;
            for (int view = 0; view < owner._viewCount; view++)
            {
                if ((source.Views & 1 << view) == 0) continue;
                ref PartRange range = ref Ranges[RangeIndex(group, view, foreground)];
                if (range.Count++ == 0) range.First = position;
            }
        }

        private void GrowRanges()
        {
            int stride = owner._viewCount * 2, needed = Groups.Count * stride;
            if (Ranges.Length < needed) Array.Resize(ref Ranges, Math.Max(needed, Math.Max(32, Ranges.Length * 2)));
            Ranges.AsSpan(needed - stride, stride).Clear();
        }

        private int FindMesh(string id)
        {
            if (owner._runtimeAssets is null) return -1;
            if (_scratch.TryFind(owner._passMeshes, true, id, out int entry)) return entry;
            Missing.Add(new(id, null, default));
            _unresolved = true;
            return -1;
        }

        private int FindMaterial(string id)
        {
            if (_scratch.TryFind(owner._passMaterials, false, id, out int entry)) return entry;
            Missing.Add(new(null, id, default));
            _unresolved = true;
            return -1;
        }

        private bool TryResolveResource(in WorldFeaturePresentationMetadata feature, WorldAssetLod requested,
            ref ResourceDepositRenderDiagnostics observed, out int mesh, out string? materialId, out WorldAssetLod actual)
        {
            bool validSelection = ResourceDepositVariantCatalog.TryResolve(feature, out _);
            // Invalid externally supplied keys are never retained as dictionary keys.
            var key = (feature.Visual, validSelection ? feature.ResourceVariant : default);
            if (!owner._resourceBindings.TryGet(key, out ResourceBinding binding))
            {
                Missing.Add(new(null, null, key));
                _unresolved = true;
            }
            return UseResource(feature, requested, validSelection, binding, ref observed, out mesh, out materialId, out actual);
        }
    }
}
