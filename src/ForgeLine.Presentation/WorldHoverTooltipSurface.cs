using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Game;
using ForgeLine.Assets;
using ForgeLine.Economy;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

internal sealed class WorldHoverTooltipSurface : IGameplayHudSurface
{
    internal const int MaxVertices = 131_072;
    private const int MaximumLines = 48;
    private readonly IGraphicsDevice _graphics;
    private readonly UiTextBatch _text;
    public void ConfigureDisplay(TacticalDisplaySettings settings)
    {
        _text.HighContrast = settings.HighContrast;
        _skin.SymbolMode = settings.MapSymbols;
    }
    private readonly GameplayHudSkin _skin;
    private readonly IGraphicsPipeline _pipeline;
    private readonly Dictionary<int, IGraphicsBuffer> _buffers = new(4);
    private readonly TooltipVertex[] _vertices = new TooltipVertex[MaxVertices];
    private int _count;
    private int _line;
    private bool _measuring;
    private double _tickSeconds;
    private HudRect _bounds;
    private float _scale;
    private int _width, _height;
    private bool _disposed;

    public WorldHoverTooltipSurface(IGraphicsDevice graphics, RuntimeAssetCatalog? runtimeAssets = null)
    {
        _graphics = graphics;
        _pipeline = FlatColorPipeline.Create(graphics);
        _text = new UiTextBatch(graphics);
        try { _skin = new(graphics, runtimeAssets, icons: true, maximumIcons: 32, mapSymbols: true); }
        catch { _text.Dispose(); _pipeline.Dispose(); throw; }
    }

    private (PresentationSnapshot? Snapshot, CultureInfo? Culture, SelectedCombatGroup? Group, FormationTemplate Formation, HoverTooltipView View, PlayerActionPanelView Panel) _resolvedFor;
    private HoverTooltipContent? _resolved;

    public UiTextDiagnostics TextDiagnostics => _text.Diagnostics;
    public GameplayHudSkinDiagnostics SkinDiagnostics => _skin.Diagnostics;
    public GameplayHudRegion Regions => GameplayHudRegion.GlobalOverlay;
    public int LastRenderedVertexCount { get; private set; }
    internal HudRect LastBounds { get; private set; }
    internal int LastLayoutLineCount { get; private set; }

    public void Render(in GameplayHudRenderContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _text.Begin();
        if (context.Graphics.Width > 0 && context.Graphics.Height > 0) _skin.Begin(context.Graphics, context.Layout.Scale);
        LastRenderedVertexCount = 0;
        LastBounds = default;
        LastLayoutLineCount = 0;
        var view = context.HoverTooltip;
        if (context.Graphics.Width != view.ViewportWidth || context.Graphics.Height != view.ViewportHeight ||
            context.Layout.Scale != view.Scale || context.InformationLayer.IsDragSelecting ||
            context.TacticalTargeting.Mode != TacticalTargetingMode.None || AimReadoutSurface.Resolve(context) is not null) return;
        var content = Resolve(context, view);
        if (content is not { } resolved) return;
        _width = context.Graphics.Width;
        _height = context.Graphics.Height;
        _scale = context.Layout.Scale * view.TextScale;
        if (_width <= 0 || _height <= 0) return;
        _count = 0;
        _line = 0;
        _tickSeconds = context.Snapshot.TickDuration.TotalSeconds;
        _measuring = true;
        EmitContent(resolved);
        int lines = _line;
        LastLayoutLineCount = lines;
        _line = 0;
        _measuring = false;
        float fitted = MathF.Min(_scale, MathF.Min(context.Layout.SafeArea.Width / 350,
            context.Layout.SafeArea.Height / (16 + lines * Leading)));
        _scale = fitted;
        if (!float.IsFinite(_scale) || _scale <= 0) return;
        if (!view.SelectionStatus)
        {
            var safe = context.Layout.SafeArea;
            float gap = 18 * context.Layout.Scale;
            float besidePointer = MathF.Max(MathF.Max(0, safe.Bottom - view.PointerPosition.Y - gap),
                MathF.Max(0, view.PointerPosition.Y - gap - safe.Y));
            _scale = MathF.Min(_scale, besidePointer / (16 + lines * Leading));
            if (_scale <= 0) return;
        }
        if(view.SelectionStatus)
        {
            Span<HudRect> occupied=stackalloc HudRect[9];
            var notifications=ActionableAlertLayout.Resolve(context.Snapshot,context.Layout,
                localFeedback:context.PreAlphaUx.Placement.Visible ? "" : context.PreAlphaUx.InteractionHint);
            RadialActionLayout.ResolveObstacles(occupied,context.Layout,context.PreAlphaUx.Onboarding,context.Operations,
                context.CombatGroups,notifications,context.ActionPanel.UnitMenu);
            float preferred=_scale;
            for(int attempt=0;attempt<13;attempt++) { // from 200 % down to 50 %
                _scale=MathF.Min(preferred,MathF.Max(.5f,preferred-attempt*.125f));
                _bounds=HoverTooltipPlacement.BesideRing(context.ActionPanel.Ring,context.Layout,occupied,
                    330*_scale,(16+lines*Leading)*_scale);
                if(!_bounds.IsEmpty) break;
            }
        }
        else _bounds=HoverTooltipPlacement.Resolve(view.PointerPosition,context.Layout,330*_scale,(16+lines*Leading)*_scale);
        if (_bounds.IsEmpty) return;
        float backgroundOpacity = view.SelectionStatus ? .86f : 1;
        if (!_skin.Panel(_bounds, "panel.tooltip", backgroundOpacity))
            Quad(_bounds, GameplayHudVisualStyle.PanelBackground with { W = backgroundOpacity });
        if (!view.SelectionStatus) _skin.State(_bounds, resolved.VisualState);
        if (!_skin.Ready) Quad(new HudRect(_bounds.X, _bounds.Y, _bounds.Width, 25 * _scale),
            GameplayHudVisualStyle.PanelHeader with { W = backgroundOpacity });
        // Without the frame, one short rail beside the title ties the card to its subject.
        if (!_skin.Ready) Quad(new HudRect(_bounds.X + _scale, _bounds.Y + 8 * _scale, MathF.Min(2 * _scale, _bounds.Width),
            MathF.Min(14 * _scale, _bounds.Height * .5f)), GameplayHudVisualStyle.Focus);
        EmitContent(resolved);
        if (!_buffers.TryGetValue(context.Graphics.FrameIndex, out var buffer))
        {
            buffer = _graphics.CreateBuffer(new GraphicsBufferDescription(MaxVertices * 24UL, GraphicsBufferMemory.Upload));
            _buffers.Add(context.Graphics.FrameIndex, buffer);
        }
        _skin.Flush(context.Graphics);
        // With the production frame, most cards have no rectangles of their own.
        if (_count > 0)
        {
            buffer.SetData<TooltipVertex>(_vertices.AsSpan(0, _count));
            context.Graphics.SetPipeline(_pipeline);
            context.Graphics.SetVertexBuffer(buffer, 24);
            context.Graphics.Draw(_count);
        }
        _text.Render(context.Graphics);
        LastRenderedVertexCount = _count + _text.VertexCount + _skin.Vertices;
        LastBounds = _bounds;
    }

    /// <summary>A card changes with the match and with its target. Between two steps of the match it stays the same.</summary>
    private HoverTooltipContent? Resolve(in GameplayHudRenderContext context, in HoverTooltipView view)
    {
        var target = view with { PointerPosition = default };
        if (ReferenceEquals(_resolvedFor.Snapshot, context.Snapshot) && ReferenceEquals(_resolvedFor.Culture, CultureInfo.CurrentUICulture) &&
            ReferenceEquals(_resolvedFor.Group, context.CombatGroups.Selection) && _resolvedFor.Formation == context.ActiveFormation &&
            _resolvedFor.View == target && _resolvedFor.Panel == context.ActionPanel) return _resolved;
        _resolvedFor = (context.Snapshot, CultureInfo.CurrentUICulture, context.CombatGroups.Selection, context.ActiveFormation, target, context.ActionPanel);
        return _resolved = HoverTooltipResolver.Resolve(context.Snapshot, view, context.ActionPanel, context.CombatGroups.Selection, context.ActiveFormation);
    }

    private void EmitContent(in HoverTooltipContent resolved)
    {
        if (resolved.Selection is { } selection && resolved.ActionTitle.Length == 0)
        {
            Title(resolved.Title, OrderSign.None, SelectionInspectorHudModel.ResolveRoleIcon(selection));
            if (selection.Count > 0) Note(resolved.Role);
            Note(resolved.FireStatus);
            if (resolved.ProductionOutput is { } output) EmitProductionOutput(output);
            if (resolved.ProductionInput is { MissingInput: true } input) EmitProductionInput(input);
            EmitSelectionStatus(selection, resolved.Group, resolved.Formation);
            if (selection.Count == 1 && resolved.BuildingConveyors is { } connections) EmitConveyorConnections(connections);
            if (selection.Count == 1 && resolved.OwnedActions is { } actions) EmitOperationalDetails(actions, selection.PrimaryEntity);
        }
        else
        {
            // While the pointer is on an order, the card is only about this order. The state of the selection stays in the crew display.
            bool action = resolved.Selection is not null;
            Title(action ? resolved.ActionTitle : resolved.Title, resolved.Sign, resolved.World is { } shown ? shown.RoleIcon : resolved.Picture);
            if (!action) Note(resolved.Role);
            Note(action ? resolved.ActionStatus : resolved.Status, resolved.Blocked);
            Note(resolved.FireStatus);
            if (!action && resolved.ProductionOutput is { } output) EmitProductionOutput(output);
            if (!action && resolved.ProductionInput is { MissingInput: true } input) EmitProductionInput(input);
            Note(resolved.WorkStatus);
            Note(resolved.Explanation);
            if (resolved.Costs is { Count: > 0 } costs) EmitAmounts(costs, "Tip.Price", stock: true);
            if (resolved.Outputs is { Count: > 0 } outputs) EmitAmounts(outputs, "Tip.Gives", stock: false);
            if (resolved.ProductionTicks is { } ticks) Field("Tip.Time", ticks * _tickSeconds, "0.#", " s");
            if (resolved.Fields is { } fields) for (int i = 0; i < fields.Count; i++) Field(fields[i].Label, HudText.Say(fields[i].Value), fields[i].Warning);
            Note(resolved.Requirement);
            if (resolved.Prerequisites is { } prerequisites)
                for (int i = 0; i < Math.Min(prerequisites.Count, 3); i++)
                    Field(prerequisites[i].DisplayName, HudText.Get(prerequisites[i].Completed ? "Tip.Done" : "Tip.NotDone"), !prerequisites[i].Completed);
            Note(resolved.Hint);
        }
        if (resolved.Feedback is { State: not PlayerCommandFeedbackState.None } feedback) EmitCommandFeedback(feedback);
        if (resolved.World is { } world) EmitWorld(world);
    }

    private void EmitProductionOutput(ProductionOutputStock output)
    {
        Heading("Tip.Output");
        Span<char> buffer = stackalloc char[128];
        for (int i = 0; i < output.Materials.Count; i++)
        {
            var material = output.Materials[i];
            var text = new TooltipTextBuilder(buffer);
            text.Number(material.Quantity, "0.##");
            if (material.Reserved > 0) { text.Append(" ("); text.Append(HudText.Get("Prod.Held")); text.Append(" "); text.Number(material.Reserved, "0.##"); text.Append(")"); }
            Amount(material.Name, text.Written, false);
        }
        if (output.MoreMaterials) Note("ADDITIONAL OUTPUT MATERIALS NOT SHOWN");
    }

    private void EmitProductionInput(ProductionInputInformation input)
    {
        Heading("Tip.MissingInput");
        Span<char> buffer = stackalloc char[128];
        for (int i = 0; i < input.MissingMaterials.Count; i++)
        {
            var amount = input.MissingMaterials[i];
            var text = new TooltipTextBuilder(buffer);
            text.Number(amount.AvailableQuantity, "0.##"); text.Append(" "); text.Append(HudText.Get("Tip.Of")); text.Append(" "); text.Number(amount.RequiredQuantity, "0.##");
            Amount(amount.DisplayName, text.Written, true);
        }
        if (input.MissingMaterials.Count == 0) Note("MATERIAL BREAKDOWN UNAVAILABLE");
        if (input.MoreMaterials) Note("ADDITIONAL INPUTS: SEE LOGISTICS REQUIREMENTS");
        Note(input.Automatic ? "AUTOMATIC PROCESSING: CONTROL INPUT DELIVERY" : "DELIVER INPUTS WITH CARGO / L LOGISTICS");
    }

    private void EmitSelectionStatus(in PlayerSelectionSummary selection, SelectedCombatGroup? group, FormationTemplate formation)
    {
        Span<char> buffer = stackalloc char[128];
        if (selection.Count != 1) Field("Crew.Selected", selection.Count, "0");
        if (group is not null)
        {
            Covered("Crew.Health", group.Health, group.HealthCount, group.LiveCount);
            Covered("Crew.Readiness", group.Readiness, group.ReadinessCount, group.LiveCount);
            Covered("Crew.Fuel", group.Fuel, group.SupplyCount, group.LiveCount);
            Covered("Ammunition", group.Ammunition, group.SupplyCount, group.LiveCount);
            Field("Tip.Order", HudText.Get(group.ObjectiveLabel));
            Field("Tip.FirePolicy", HudText.Get(group.PolicyLabel));
            Field("Formation", HudText.Get(formation switch { FormationTemplate.Line => "FORMATION LINE", FormationTemplate.Column => "FORMATION COLUMN",
                FormationTemplate.Wedge => "FORMATION WEDGE", _ => "FORMATION COMPACT" }));
            for (int index = 0; index < 8; index++)
                if (group.Composition(index) > 0) Field(SelectedCombatGroup.TypeLabel(index), group.Composition(index), "0");
            if (group.DamagedCount > 0) Field("Damaged", group.DamagedCount, "0", warning: true);
            if (group.UnsuppliedCount > 0) Field("Tip.Unsupplied", group.UnsuppliedCount, "0", warning: true);
            return;
        }
        if (!selection.HasSingleEntityDetails) return;
        var details = new PlayerHoverSummary(selection.PrimaryEntity, default, default, default,
            selection.DisplayName, default, selection);
        EmitWorld(details, includeWorkState: true);
        if (selection.HasInventory) Field("Crew.Stock", selection.InventoryQuantity, "N0");
    }

    private void EmitConveyorConnections(BuildingConveyorConnectionSnapshot connections)
    {
        if (connections.Unavailable) { Note("CONVEYORS: CONNECTION UNAVAILABLE"); return; }
        if (connections.Ports.Count == 0) return;
        Heading("Tip.Conveyors");
        Span<char> buffer = stackalloc char[256];
        const int maximumRows = 6;
        for (int i = 0; i < Math.Min(maximumRows, connections.Ports.Count); i++)
        {
            BuildingConveyorPortView port = connections.Ports[i];
            var name = new TooltipTextBuilder(buffer);
            name.Append(HudText.Get(port.Role switch { BuildingConveyorPortRole.Input => "Tip.PortIn", BuildingConveyorPortRole.Output => "Tip.PortOut", _ => "Tip.PortFree" }));
            name.Append(", "); name.Append(HudText.Get("Side." + port.Facing));
            string state = port.Attachment switch
            {
                BuildingConveyorAttachmentState.Blocked => "BLOCKED",
                BuildingConveyorAttachmentState.Invalid => "INVALID",
                BuildingConveyorAttachmentState.Attached => port.Transport switch
                {
                    null => "CONNECTED",
                    ConveyorLinkStatus.Flowing => "FLOWING",
                    ConveyorLinkStatus.Offline => "ConveyorOffline",
                    ConveyorLinkStatus.Congested => "ConveyorCongested",
                    ConveyorLinkStatus.Damaged => "ConveyorDamaged",
                    ConveyorLinkStatus.Critical => "ConveyorCritical",
                    ConveyorLinkStatus.Destroyed => "ConveyorDestroyed",
                    ConveyorLinkStatus.Blocked => "ConveyorBlocked",
                    ConveyorLinkStatus.Disconnected => "ConveyorDisconnected",
                    _ => "CONNECTED"
                },
                _ => port.Role == BuildingConveyorPortRole.Available ? "Tip.Free" : "DISCONNECTED"
            };
            Row(name.Written, HudText.Get(state), port.Attachment is BuildingConveyorAttachmentState.Blocked or BuildingConveyorAttachmentState.Invalid ||
                port.Transport is ConveyorLinkStatus.Destroyed or ConveyorLinkStatus.Blocked or ConveyorLinkStatus.Critical);
            if (port.Role != BuildingConveyorPortRole.Available) Note(port.Materials);
        }
        if (connections.Ports.Count > maximumRows) Field("Tip.MorePorts", connections.Ports.Count - maximumRows, "0");
    }

    private void EmitOperationalDetails(PlayerActionSnapshot actions, ForgeLine.Core.EntityId selected)
    {
        if (actions.Production is { } production && production.Entity == selected) Field("Crew.Orders", production.Requests.Count, "0");
        if (actions.UnitProduction is { } units && units.Entity == selected) Field("Crew.Orders", units.Requests.Count, "0");
        if (actions.Logistics is { } logistics && logistics.Entity == selected)
        {
            if (logistics.InventoryCapacity > 0) Field("Tip.Storage", logistics.InventoryQuantity, "N0", maximum: logistics.InventoryCapacity);
            if (logistics.Cargo is { } cargo) Field("Crew.Load", cargo.CargoQuantity, "N0");
        }
        if (actions.Supply is { } supply && supply.Entity == selected)
        {
            if (supply.DriveFuelCapacity > 0) Field("Tip.Tank", supply.DriveFuelQuantity, "N0", maximum: supply.DriveFuelCapacity);
            if (supply.IsSupplyTruck)
            {
                Field("Tip.CargoFuel", supply.CargoFuel, "N0");
                Field("Tip.CargoAmmunition", supply.CargoAmmunition, "N0");
            }
        }
    }

    private void Covered(string label, double value, int count, int all)
    {
        if (count == 0 || !double.IsFinite(value)) return;
        Span<char> buffer = stackalloc char[64]; var text = new TooltipTextBuilder(buffer);
        text.Number(value * 100, "0"); text.Append(" %");
        if (count < all) { text.Append(" ("); text.Number(count, "0"); text.Append("/"); text.Number(all, "0"); text.Append(")"); }
        Row(HudText.Get(label), text.Written, value <= .25);
    }

    private void EmitCommandFeedback(in PlayerCommandFeedback feedback)
    {
        Heading("Tip.LastOrder");
        Span<char> buffer = stackalloc char[96]; var text = new TooltipTextBuilder(buffer);
        text.Append(HudText.Get(feedback.State switch { PlayerCommandFeedbackState.Accepted => "ACCEPTED", PlayerCommandFeedbackState.Partial => "PARTIAL", _ => "REJECTED" }));
        if (feedback.AcceptedTargets + feedback.RejectedTargets > 1)
        { text.Append(": "); text.Number(feedback.AcceptedTargets, "0"); text.Append(" "); text.Append(HudText.Get("Tip.Of")); text.Append(" "); text.Number(feedback.AcceptedTargets + feedback.RejectedTargets, "0"); }
        Line(text.Written);
        Note(PlayerActionDockHudModel.ResolveCommandFeedbackReason(feedback), feedback.State != PlayerCommandFeedbackState.Accepted);
    }

    private void EmitWorld(in PlayerHoverSummary world, bool includeWorkState = false)
    {
        if (world.Category == PlayerHoverCategory.Bridge)
        {
            Note(world.Requirement);
            return;
        }
        var details = world.OwnedDetails;
        Span<char> text = stackalloc char[160];
        if (world.EnemyRank != UnitRank.None) Line(RankText.Of(world.EnemyRank));
        if (details.Experience is { } experience)
        {
            if (experience.Points > 0) Line(RankText.Results(experience));
            if (experience.Rank != UnitRank.None) Line(RankText.Bonuses(experience));
        }
        if (details.TacticalProtection is { } protection)
        {
            if (protection.IsInfantry)
            {
                var cover = new TooltipTextBuilder(text);
                if (protection.DamageMultiplier < 1)
                {
                    cover.Append("-"); cover.Number((1 - protection.DamageMultiplier) * 100, "0"); cover.Append(" % ");
                    cover.Append(HudText.Get("Crew.Damage")); cover.Append(" ("); cover.Append(HudText.Get(protection.CoverName)); cover.Append(")");
                }
                else cover.Append(HudText.Get("Crew.NoCover"));
                Row(HudText.Get("Crew.Cover"), cover.Written, false);
            }
            else if (protection.CoverName.Length > 0) Note("INFANTRY COVER: VEHICLE NOT PROTECTED");
            if (protection.ScreenName.Length > 0)
            {
                Field("Tip.Screen", HudText.Get(protection.ScreenName));
                Note("SCREEN BYPASS WITHIN 32m / RADAR CAN DETECT");
            }
        }
        if (details.HasHealth) Percent("Crew.Health", details.HealthFraction);
        if (details.HasSupply)
        {
            if (details.SupplyStatus != BattlefieldSupplyStatus.Supplied) Field("Strip.Supply", HudText.Get(SelectionInspectorHudModel.ResolveSupplyLabel(details.SupplyStatus)), true);
            // A gun in a fixed position has no tank.
            if (details.CommonBuildingId != BuildingIds.WeaponPosition && details.CommonBuildingId != BuildingIds.AirDefencePosition) Percent("Crew.Fuel", details.FuelFraction);
            Percent("Ammunition", details.AmmunitionFraction);
        }
        if (details.HasReadiness) Percent("Crew.Readiness", details.Readiness);
        if (details.HasReadiness && details.Strength is { } strength) Percent("Crew.Strength", strength);
        if (details.Count == 1)
        {
            Note(BattlefieldStatusText.Suppression(details.BattlefieldStatus), true);
            if (details.BattlefieldStatus.Resupplying) Note("RESUPPLY ORDER ACTIVE");
            if (details.BattlefieldStatus.FireMission is not null || details.HasSupply && details.AmmunitionFraction <= 0)
                Note(BattlefieldStatusText.Fire(details.BattlefieldStatus, details.HasSupply, details.AmmunitionFraction));
        }
        if (details.HasPower) Field("Crew.Energy", HudText.Get(details.PowerState switch { PowerOperationalState.Powered => "Crew.Powered", PowerOperationalState.Brownout => "Crew.Brownout", _ => "Crew.NoPower" }),
            details.PowerState != PowerOperationalState.Powered);
        if (details.Work.Kind != PlayerWorkKind.None)
        {
            var progress = new TooltipTextBuilder(text);
            if (double.IsFinite(details.Work.Progress)) { progress.Number(details.Work.Progress * 100, "0"); progress.Append(" %"); }
            Row(HudText.Get(details.Work.Activity), progress.Written, false);
            bool blocked = details.Work.State == PlayerWorkState.Blocked;
            if (includeWorkState || !blocked) Field("Ops.State", HudText.Get(SelectionInspectorHudModel.ResolveWorkStateLabel(details.Work.State)), blocked);
            if ((includeWorkState || blocked) && !string.IsNullOrWhiteSpace(details.Work.BlockReason)) Note(HudText.State(details.Work.BlockReason), blocked);
        }
        if (world.RemainingQuantity is { } remaining) Field("Tip.Remaining", remaining, "N0");
        if (world.Requirement.Length > 0 && world.Category != PlayerHoverCategory.Conveyor) Field("Tip.Needs", HudText.Get(world.Requirement));
    }

    private void Percent(string label, double value)
    {
        Span<char> text = stackalloc char[32];
        var builder = new TooltipTextBuilder(text);
        if (double.IsFinite(value)) { builder.Number(value * 100, "0"); builder.Append(" %"); }
        else builder.Append(HudText.Get("Ops.Unknown"));
        Row(HudText.Get(label), builder.Written, value <= .25);
    }

    /// <summary>One line for every resource: the sign, the name, and the amount. Missing amounts have the warning color and a mark.</summary>
    private void EmitAmounts(IReadOnlyList<PlayerActionResourceAmount> amounts, string heading, bool stock)
    {
        Heading(heading);
        Span<char> text = stackalloc char[64];
        for (int i = 0; i < Math.Min(amounts.Count, 7); i++)
        {
            var amount = amounts[i];
            var builder = new TooltipTextBuilder(text);
            builder.Number(amount.RequiredQuantity, "N0");
            if (stock) { builder.Append(" ("); builder.Append(HudText.Get("Tip.Have")); builder.Append(" "); builder.Number(amount.AvailableQuantity, "N0"); builder.Append(")"); }
            Amount(amount.DisplayName, builder.Written, stock && !amount.IsAvailable, ResourcePowerHudModel.GetResourceIcon(amount.ResourceId));
        }
    }

    private void Amount(string name, ReadOnlySpan<char> value, bool missing, RtsUiIcon icon = RtsUiIcon.None)
    {
        float indent = 0;
        if (icon != RtsUiIcon.None && _skin.Ready)
        {
            indent = 18;
            if (!_measuring && _line < MaximumLines) _skin.Icon(icon, _bounds.X + 8 * _scale, _bounds.Y + (8 + _line * Leading + 1) * _scale, 14 * _scale);
        }
        Row(HudText.Get(name), value, missing, indent);
    }

    private void Field(string label, double value, string format, string unit = "", double maximum = 0, bool warning = false)
    {
        Span<char> text = stackalloc char[64];
        var builder = new TooltipTextBuilder(text);
        builder.Number(value, format);
        if (maximum > 0) { builder.Append(" "); builder.Append(HudText.Get("Tip.Of")); builder.Append(" "); builder.Number(maximum, format); }
        builder.Append(unit);
        Row(HudText.Get(label), builder.Written, warning);
    }

    private void Field(string label, string value, bool warning = false) => Row(HudText.Get(label), value, warning);

    /// <summary>A quiet name on the left and a strong value on the right. A value that is too long goes to the next line.</summary>
    private void Row(ReadOnlySpan<char> label, ReadOnlySpan<char> value, bool warning, float indent = 0)
    {
        if (_line >= MaximumLines || label.IsEmpty && value.IsEmpty) return;
        float size = UiTypography.Style(UiTextRole.Tooltip).Size;
        float labelWidth = UiFontMetrics.Default.Measure(label, size) + indent, valueWidth = UiFontMetrics.Default.Measure(value, size, true);
        if (labelWidth + 12 + valueWidth > 312) { Line(label); Line(value, true); return; }
        if (_measuring) { _line++; return; }
        float y = _bounds.Y + (8 + _line++ * Leading) * _scale, left = _bounds.X + (8 + indent) * _scale, right = _bounds.Right - 8 * _scale;
        if (y + 7 * _scale > _bounds.Bottom - 4 * _scale) return;
        // A fine line leads the eye from the name to the value.
        float from = left + (labelWidth - indent + 5) * _scale, to = right - (valueWidth + 5) * _scale;
        if (to - from > 8 * _scale) Rule(new HudRect(from, y + 10 * _scale, to - from, MathF.Max(1, _scale)), GameplayHudVisualStyle.TextSecondary with { W = .22f });
        _text.Add(label, left, y, size * _scale, GameplayHudVisualStyle.TextSecondary, _width, _height, right - left);
        _text.Add(value, right - valueWidth * _scale, y, size * _scale, warning ? GameplayHudVisualStyle.Warning : GameplayHudVisualStyle.TextPrimary, _width, _height, valueWidth * _scale + 2, bold: true);
    }

    private void Heading(string label)
    {
        if (_line >= MaximumLines - 1) return;
        if (!_measuring)
            Rule(new HudRect(_bounds.X + 8 * _scale, _bounds.Y + (8 + _line * Leading + 7) * _scale, _bounds.Width - 16 * _scale, MathF.Max(1, _scale)), GameplayHudVisualStyle.TextSecondary with { W = .5f });
        _line++;
        Line(HudText.Get(label), true);
    }

    private void Title(string title, OrderSign sign, RtsUiIcon picture)
    {
        bool drawn = _skin.Ready && (sign != OrderSign.None || picture != RtsUiIcon.None);
        float size = UiTypography.Style(UiTextRole.SectionHeading).Size;
        if (!_measuring)
        {
            float x = _bounds.X + 8 * _scale, y = _bounds.Y + 8 * _scale;
            if (drawn && sign != OrderSign.None) _skin.Order(sign, x, y, 24 * _scale, Vector4.One);
            else if (drawn) _skin.Icon(picture, x, y, 24 * _scale);
            if (drawn) x += 32 * _scale;
            _text.Add(HudText.Say(title), x, y + 3 * _scale, size * _scale, GameplayHudVisualStyle.TextPrimary, _width, _height, _bounds.Right - 8 * _scale - x, bold: true);
        }
        _line += 2;
    }

    /// <summary>Sentences in the language of the player. Every sentence starts on a new line.</summary>
    private void Note(ReadOnlySpan<char> text, bool warning = false)
    {
        Span<char> buffer = stackalloc char[512];
        while (!text.IsEmpty)
        {
            int semicolon = text.IndexOf("; "), period = text.IndexOf(". ");
            int end = semicolon < 0 ? period : period < 0 ? semicolon : Math.Min(semicolon, period);
            var part = end < 0 ? text : text[..end];
            text = end < 0 ? default : text[(end + 2)..];
            Line(HudText.Say(part.Trim().TrimEnd('.'), buffer), color: warning ? GameplayHudVisualStyle.Warning : null);
        }
    }

    private const float Leading = 16;
    internal static int WrappedPrefix(ReadOnlySpan<char> text, bool primary, bool nativeText)
    {
        int fit = nativeText ? UiFontMetrics.Default.FitPrefix(text, 312, UiTypography.Style(UiTextRole.Tooltip).Size, primary) : Math.Min(48, text.Length);
        if (fit >= text.Length) return text.Length;
        int space = text[..Math.Max(0, fit)].LastIndexOf(' ');
        return Math.Max(1, space > 0 ? space : fit);
    }

    private void Line(ReadOnlySpan<char> text, bool primary = false, Vector4? color = null)
    {
        while (!text.IsEmpty && _line < MaximumLines)
        {
            int length = WrappedPrefix(text, primary, _text.Ready);
            SingleLine(text[..length], primary, color);
            text = text[length..].TrimStart();
        }
    }

    private void SingleLine(ReadOnlySpan<char> text, bool primary, Vector4? tint)
    {
        if (text.IsEmpty || _line >= MaximumLines) return;
        if (_measuring) { _line++; return; }
        float x = _bounds.X + 8 * _scale;
        float y = _bounds.Y + (8 + _line++ * Leading) * _scale;
        if (y + 7 * _scale > _bounds.Bottom - 4 * _scale) return;
        int characters = Math.Min(48, Math.Max(0, (int)((_bounds.Width - 16 * _scale) / (6.4f * _scale))));
        var color = tint ?? (primary ? GameplayHudVisualStyle.TextPrimary : GameplayHudVisualStyle.TextSecondary);
        float size = UiTypography.Style(UiTextRole.Tooltip).Size * _scale, right = _bounds.Right - 8 * _scale;
        // A reading such as "HEALTH: 85 %" keeps a quiet label and a strong value.
        int split = primary || tint is not null ? -1 : text.IndexOf(": ");
        if (split > 0 && _text.Ready)
        {
            var label = text[..(split + 2)];
            _text.Add(label, x, y, size, color, _width, _height, right - x);
            float valueX = x + UiFontMetrics.Default.Measure(label, size);
            if (valueX < right) _text.Add(text[(split + 2)..], valueX, y, size, GameplayHudVisualStyle.TextPrimary, _width, _height, right - valueX);
            return;
        }
        if (_text.Add(text, x, y, size, color, _width, _height, right - x, primary)) return;
        for (int i = 0; i < Math.Min(text.Length, characters); i++)
        {
            string pattern = HudOverlayPrimitives.TextGlyphPattern(char.ToUpperInvariant(text[i]));
            if (pattern.Length != 35) continue;
            for (int pixel = 0; pixel < 35; pixel++)
                if (pattern[pixel] == '1')
                    Quad(new HudRect(x + (i * 6.4f + pixel % 5) * _scale,
                        y + pixel / 5 * _scale, _scale, _scale), color);
        }
    }

    private void Rule(HudRect rect, Vector4 color)
    {
        if (!_skin.Rule(rect, color)) Quad(rect, color);
    }

    private void Quad(HudRect rect, Vector4 color)
    {
        if (_count > MaxVertices - 6) return;
        var a = new Vector2(rect.X / _width * 2 - 1, 1 - rect.Y / _height * 2);
        var b = new Vector2(rect.Right / _width * 2 - 1, 1 - rect.Bottom / _height * 2);
        _vertices[_count++] = new(a, color);
        _vertices[_count++] = new(b, color);
        _vertices[_count++] = new(new Vector2(b.X, a.Y), color);
        _vertices[_count++] = new(a, color);
        _vertices[_count++] = new(new Vector2(a.X, b.Y), color);
        _vertices[_count++] = new(b, color);
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var buffer in _buffers.Values) buffer.Dispose();
        _buffers.Clear();
        _skin.Dispose();
        _text.Dispose();
        _pipeline.Dispose();
        _disposed = true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct TooltipVertex(Vector2 Position, Vector4 Color);

    private ref struct TooltipTextBuilder(Span<char> buffer)
    {
        private readonly Span<char> _buffer = buffer;
        private int _length;
        public readonly ReadOnlySpan<char> Written => _buffer[.._length];
        public void Append(string value)
        {
            int length = Math.Min(value.Length, _buffer.Length - _length);
            value.AsSpan(0, length).CopyTo(_buffer[_length..]);
            _length += length;
        }
        public void Number(double value, string format)
        {
            if (value.TryFormat(_buffer[_length..], out int written, format, HudText.Numbers)) _length += written;
        }
    }
}
