using System.Numerics;
using System.Security.Cryptography;
using ForgeLine.Game;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using ForgeLine.Input;
using ForgeLine.Presentation;
using ForgeLine.UI;

namespace ForgeLine.Client;

internal enum UiReferenceScenario
{
    World, Menu, MenuFocus, MenuDisabled, MenuReveal, Loading, LoadingError,
    NewGame, LoadGame, LoadEmpty, LoadBroken, SettingsLong, ControlsLong, Pause, Credits,
    ResourcePressure, LowPower, SupplyCritical, MixedSelection, Targeting, QueueBlocked,
    Technology, Contacts, DockFocus, DockHover, DockPressed, DockPending, DockAccepted,
    DockRejected, MinimapStrategic, Onboarding, SettingsAudio, SettingsGraphics, Controls,
    SettingsGeneral, SettingsBindings, BindingConflict, DisplayTrial, PauseSettings, MenuHover, MenuPressed,
    SelectionUnit, SelectionBuilding, SelectionEmpty, SelectionLongName, MissingPlayerData, GameplayTooltip, GroupSummary, ResourceUnknown, SelectedGroup,
    Operations, OperationsEmpty, OperationsMissing, ProductionQueue, LogisticsBlocked, SupplyPolicy, TechnologyBlocked, DockQueueTooltip, DockTechnologyTooltip,
    LogisticsInputs, LogisticsPolicyTooltip,
    NotificationsCollapsed, NotificationsExpanded, NotificationDetails,
    OnboardingClosing25, OnboardingClosing50, OnboardingClosing75, OnboardingCollapsed,
    OnboardingOpening25, OnboardingOpening50, OnboardingOpening75,
    OperationsRuleDraft, OperationsRulePending, OperationsRuleRejected, OperationsRuleManagedPause, OperationsRuleManualOverride,
    RingConstruction, RingProduction, RingUnits, RingLogistics, RingSupply, RingTactical, RingTechnology, RingParameters,
    RingPending, RingEdge, RingTooltip, RingOpening50, RingClosing50, RingOffscreen, RingSelectionStatus, GroupRing, GroupRingTools, GroupRingPartial, GroupRingEdge, GroupRingStatus,
    SituationMap, PlanningPause, ProductionOverview, PolicyTemplates, MatchReport, MatchReportLog,
    UnitMenu, UnitMenuValues, Units
}

/// <summary>Named authored read models for the existing reference capture lane; never dispatches input.</summary>
internal static class UiReferenceStates
{
    private static readonly (UiReferenceScenario Left, UiReferenceScenario Right)[] s_distinct =
    [
        (UiReferenceScenario.Menu, UiReferenceScenario.MenuFocus),
        (UiReferenceScenario.Menu, UiReferenceScenario.MenuDisabled),
        (UiReferenceScenario.Menu, UiReferenceScenario.MenuReveal),
        (UiReferenceScenario.Menu, UiReferenceScenario.MenuHover),
        (UiReferenceScenario.MenuHover, UiReferenceScenario.MenuPressed),
        (UiReferenceScenario.Contacts, UiReferenceScenario.DockHover),
        (UiReferenceScenario.DockHover, UiReferenceScenario.DockPressed),
        (UiReferenceScenario.DockPending, UiReferenceScenario.DockAccepted),
        (UiReferenceScenario.DockAccepted, UiReferenceScenario.DockRejected),
        (UiReferenceScenario.OperationsRuleDraft, UiReferenceScenario.OperationsRulePending),
        (UiReferenceScenario.OperationsRulePending, UiReferenceScenario.OperationsRuleRejected),
        (UiReferenceScenario.OperationsRuleManagedPause, UiReferenceScenario.OperationsRuleManualOverride)
    ];

    internal static void ConfirmDistinct(Dictionary<string, string> hashes, string scope, UiReferenceScenario state, byte[] rgba)
    {
        string hash = Convert.ToHexString(SHA256.HashData(rgba));
        hashes.Add(scope + state, hash);
        foreach (var (left, right) in s_distinct)
        {
            if (state != left && state != right) continue;
            var other = state == left ? right : left;
            if (hashes.TryGetValue(scope + other, out string? previous) && previous == hash)
                throw new InvalidDataException($"UI states {state} and {other} have identical native pixels in {scope}.");
        }
    }

    internal static bool IsFrontend(UiReferenceScenario state) => state is >= UiReferenceScenario.Menu and <= UiReferenceScenario.Credits or
        UiReferenceScenario.SettingsAudio or UiReferenceScenario.SettingsGraphics or UiReferenceScenario.Controls or
        UiReferenceScenario.SettingsGeneral or UiReferenceScenario.SettingsBindings or UiReferenceScenario.BindingConflict or
        UiReferenceScenario.DisplayTrial or UiReferenceScenario.PauseSettings or UiReferenceScenario.MenuHover or UiReferenceScenario.MenuPressed or UiReferenceScenario.Units;

    internal static FrontendSurfaceView Frontend(UiReferenceScenario state, int width, int height, uint dpi, float scale)
    {
        var menu = FrontendPresentationAdapter.MainMenu(new MainMenuModel(state != UiReferenceScenario.MenuDisabled));
        var view = state switch
        {
            UiReferenceScenario.Menu or UiReferenceScenario.MenuDisabled => menu,
            UiReferenceScenario.MenuFocus => menu with { MenuEntries = menu.MenuEntries.Select((x, i) => x with { IsFocused = i == 2 }).ToArray() },
            UiReferenceScenario.MenuHover => menu with { MenuEntries = menu.MenuEntries.Select((entry,i)=>entry with { IsHovered = i==1 }).ToArray() },
            UiReferenceScenario.MenuPressed => menu with { MenuEntries = menu.MenuEntries.Select((entry,i)=>entry with { IsHovered = i==1, IsPressed = i==1 }).ToArray() },
            UiReferenceScenario.SettingsGeneral => Settings(FrontendSettingsSection.General),
            UiReferenceScenario.SettingsBindings => Settings(FrontendSettingsSection.Bindings),
            UiReferenceScenario.BindingConflict => BindingConflict(),
            UiReferenceScenario.DisplayTrial => FrontendPresentationAdapter.Settings(new SettingsModel(ClientSettingsFrontendAdapter.ToSnapshot(new ClientUserSettings())),
                displayFeedback:GraphicsSettingsText.Get("DisplayPreview") + " / 14s",displayPreviewActive:true),
            UiReferenceScenario.PauseSettings => Settings(FrontendSettingsSection.General) with { PauseContext = true, SecondaryAction = "BACK TO PAUSE" },
            UiReferenceScenario.MenuReveal => menu with { Motion = new UiMotionView(.5f, .5f, 0) },
            UiReferenceScenario.Loading => FrontendSurfaceView.Loading("RESTORING TICK 750 / 1000", true, .75f),
            UiReferenceScenario.LoadingError => FrontendSurfaceView.Loading("LOAD FAILED - SAVE DATA IS CORRUPT", false, 0) with { IsError = true },
            UiReferenceScenario.NewGame => FrontendPresentationAdapter.NewGame(new NewGameModel()),
            UiReferenceScenario.LoadEmpty => FrontendPresentationAdapter.LoadGame(new LoadGameModel([])),
            UiReferenceScenario.LoadGame or UiReferenceScenario.LoadBroken => FrontendPresentationAdapter.LoadGame(new LoadGameModel(
                [new("reference", "SAVE / ÄÖÜ äöü ß / " + new string('W', 96), "reference.json", 1234,
                    state == UiReferenceScenario.LoadBroken ? LoadGameEntryState.Corrupt : LoadGameEntryState.Available)])),
            UiReferenceScenario.SettingsLong => FrontendPresentationAdapter.Settings(new SettingsModel(ClientSettingsFrontendAdapter.ToSnapshot(new ClientUserSettings()))) with
            { DetailLines = [new("AUFLÖSUNG / ÄÖÜ / " + new string('W', 72), "3840 X 2160 / " + new string('W', 120), IsFocused: true, CanDecrease: true, CanIncrease: true)] },
            UiReferenceScenario.ControlsLong => FrontendPresentationAdapter.Controls(new RtsCameraBindings()) with
            { DetailLines = [new("TASTATUR / ÄÖÜ / " + new string('W', 120), "CTRL + SHIFT / " + new string('W', 160))] },
            UiReferenceScenario.Pause => FrontendPresentationAdapter.PauseMenu(new PauseMenuModel()),
            UiReferenceScenario.Units => FrontendPresentationAdapter.Units(new UnitLibraryModel(DirectorateContent.CreateUnitCatalog().Definitions), turns: false),
            UiReferenceScenario.Credits => FrontendPresentationAdapter.Credits(),
            UiReferenceScenario.Controls => FrontendPresentationAdapter.Controls(new RtsCameraBindings()),
            UiReferenceScenario.SettingsAudio => Settings(FrontendSettingsSection.Audio),
            UiReferenceScenario.SettingsGraphics => Settings(FrontendSettingsSection.Graphics),
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };
        return view with { Layout = FrontendGeometry.Resolve(width, height, scale, dpi, view.Kind == FrontendSurfaceKind.Controls, state == UiReferenceScenario.Units) };
    }

    internal static bool IsOnboarding(UiReferenceScenario state) => state == UiReferenceScenario.Onboarding ||
        state is >= UiReferenceScenario.OnboardingClosing25 and <= UiReferenceScenario.OnboardingOpening75;

    internal static float OnboardingCollapse(UiReferenceScenario state) => state switch
    {
        UiReferenceScenario.OnboardingClosing25 or UiReferenceScenario.OnboardingOpening75 => UiMotionTimeline.SmoothStep(OnboardingPresentation.Duration * .25, OnboardingPresentation.Duration),
        UiReferenceScenario.OnboardingClosing50 or UiReferenceScenario.OnboardingOpening50 => .5f,
        UiReferenceScenario.OnboardingClosing75 or UiReferenceScenario.OnboardingOpening25 => UiMotionTimeline.SmoothStep(OnboardingPresentation.Duration * .75, OnboardingPresentation.Duration),
        UiReferenceScenario.OnboardingCollapsed => 1,
        _ => 0
    };

    private static FrontendSurfaceView BindingConflict()
    {
        var model = new SettingsModel(ClientSettingsFrontendAdapter.ToSnapshot(new ClientUserSettings()));
        var interaction = new SettingsInteractionModel();
        interaction.Focus(FrontendSettingsField.BindingKey);
        for(int i=0;i<512 && interaction.CanApply;i++) interaction.Adjust(model,1);
        if(interaction.CanApply) throw new InvalidDataException("Binding conflict fixture could not use an actual validation conflict.");
        return FrontendPresentationAdapter.Settings(model,interaction);
    }
    private static FrontendSurfaceView Settings(FrontendSettingsSection section)
    {
        var interaction = new SettingsInteractionModel();
        interaction.SelectSection(section);
        return FrontendPresentationAdapter.Settings(
            new SettingsModel(ClientSettingsFrontendAdapter.ToSnapshot(new ClientUserSettings())), interaction);
    }

    internal static (PresentationSnapshot Snapshot, PlayerActionPanelView Panel) Hud(PresentationSnapshot source,
        UiReferenceScenario state, int width, int height, uint dpi, float scale)
    {
        if (ObjectActionRingCapture.IsRing(state)) return ObjectActionRingCapture.Fixture(source,state,width,height,dpi,scale);
        if (state == UiReferenceScenario.World) return (source, default);
        if (IsRules(state)) return (BattlefieldHudCapture.State(source, "Production"), default);
        if (IsFrontend(state)) return (source, default);
        string dockState = state switch
        {
            UiReferenceScenario.QueueBlocked or UiReferenceScenario.LogisticsBlocked or UiReferenceScenario.SupplyPolicy or UiReferenceScenario.TechnologyBlocked or UiReferenceScenario.DockQueueTooltip => "Blocked", UiReferenceScenario.DockPending => "Pending",
            UiReferenceScenario.DockAccepted => "Accepted", UiReferenceScenario.DockRejected => "Rejected",
            UiReferenceScenario.Technology or UiReferenceScenario.ProductionQueue or UiReferenceScenario.DockTechnologyTooltip => "Queue", _ => "Ready"
        };
        var mode = state is UiReferenceScenario.Technology or UiReferenceScenario.TechnologyBlocked or UiReferenceScenario.DockTechnologyTooltip ? PlayerActionPanelMode.Technology :
            state == UiReferenceScenario.ProductionQueue ? PlayerActionPanelMode.Production :
            state is UiReferenceScenario.LogisticsBlocked or UiReferenceScenario.LogisticsInputs or UiReferenceScenario.LogisticsPolicyTooltip ? PlayerActionPanelMode.Logistics :
            state == UiReferenceScenario.SupplyPolicy ? PlayerActionPanelMode.Supply :
            state == UiReferenceScenario.Targeting ? PlayerActionPanelMode.Tactical :
            state is UiReferenceScenario.Contacts or UiReferenceScenario.DockFocus or UiReferenceScenario.DockHover or UiReferenceScenario.DockPressed
                ? PlayerActionPanelMode.Construction : PlayerActionPanelMode.UnitProduction;
        var owner=source.PlayerExperience!.Value.Player;
        var category=mode is PlayerActionPanelMode.Supply or PlayerActionPanelMode.Tactical
            ? ControllableEntityCategory.Unit : ControllableEntityCategory.Building;
        var anchor=source.Instances.ToArray().First(i=>i.Selectable.IsSelectable && i.Selectable.Owner==owner &&
            (i.Selectable.Category & category)!=0).Entity;
        var (snapshot, panel) = CommandDockCapture.Fixture(source, mode, dockState, width, height, dpi, scale, anchor);
        panel = panel with { SelectedIndex = state == UiReferenceScenario.DockFocus || state == UiReferenceScenario.ProductionQueue ? 1 :
            state is UiReferenceScenario.QueueBlocked or UiReferenceScenario.DockQueueTooltip ? 2 : 0,
            HoveredIndex = state is UiReferenceScenario.DockHover or UiReferenceScenario.DockPressed ? 1 : -1,
            PointerPressed = state == UiReferenceScenario.DockPressed };
        if (state == UiReferenceScenario.LogisticsInputs)
            panel = panel with { SelectedIndex = snapshot.PlayerActions!.Logistics!.Policies.Count, LogisticsSteps = 1 };
        if (state is UiReferenceScenario.ResourcePressure or UiReferenceScenario.LowPower or UiReferenceScenario.SupplyCritical)
        {
            snapshot = BattlefieldHudCapture.State(snapshot, state == UiReferenceScenario.SupplyCritical ? "Supply" :
                "Production");
            if (state == UiReferenceScenario.ResourcePressure)
                snapshot = CopyExperience(snapshot, snapshot.PlayerExperience!.Value with { Resources = new(0, 1, 0, 2, 0, 0, 0) });

        }
        if (state is UiReferenceScenario.SelectionUnit or UiReferenceScenario.SelectionBuilding or UiReferenceScenario.SelectionLongName)
        {
            snapshot = BattlefieldHudCapture.State(snapshot, state == UiReferenceScenario.SelectionBuilding ? "Production" : "Supply");
            if (state == UiReferenceScenario.SelectionLongName)
                snapshot = CopyExperience(snapshot, snapshot.PlayerExperience!.Value with
                { Selection = snapshot.PlayerExperience.Value.Selection with { DisplayName = "Armoured reconnaissance and mobile support detachment " + new string('W', 240) } });
        }
        if (state == UiReferenceScenario.SelectionEmpty)
            snapshot = CopyExperience(snapshot, snapshot.PlayerExperience!.Value with { Selection = PlayerSelectionSummary.Empty });
        if (state == UiReferenceScenario.MissingPlayerData)
            snapshot = new(snapshot.Tick, snapshot.TickDuration, snapshot.SimulationEntityCount, snapshot.Instances, snapshot.Intelligence, snapshot.SessionId);
        if (state == UiReferenceScenario.ResourceUnknown)
            snapshot = CopyExperience(snapshot, snapshot.PlayerExperience!.Value with
            { Resources = new(double.NaN,double.NaN,double.NaN,double.NaN,double.NaN,double.NaN,double.NaN),
                Power = snapshot.PlayerExperience.Value.Power with { Generation = double.NaN, Demand = double.NaN } });
        if (IsOnboarding(state))
            snapshot = new(snapshot.Tick, snapshot.TickDuration, snapshot.SimulationEntityCount, snapshot.Instances,
                snapshot.Intelligence, snapshot.SessionId, snapshot.PlayerExperience, playerActions: snapshot.PlayerActions,
                guidance: new PlayerGuidanceSummary(snapshot.SessionId, snapshot.Tick, snapshot.PlayerExperience!.Value.Player, default));
        if (state is UiReferenceScenario.Operations or UiReferenceScenario.OperationsEmpty or UiReferenceScenario.OperationsMissing)
        {
            snapshot = BattlefieldHudCapture.State(snapshot, "Production");
            var data = snapshot.Operations!;
            if (state != UiReferenceScenario.Operations)
                snapshot = new(snapshot.Tick,snapshot.TickDuration,snapshot.SimulationEntityCount,snapshot.Instances,snapshot.Intelligence,snapshot.SessionId,
                    snapshot.PlayerExperience,playerActions:snapshot.PlayerActions,vfxMetrics:snapshot.VfxMetrics,alerts:snapshot.Alerts,
                    operations: state == UiReferenceScenario.OperationsMissing ? null : new(data.Session,data.Tick,data.Player,[],data.Resources,[],0,0));
            panel = default;
        }
        if (state is UiReferenceScenario.NotificationsCollapsed or UiReferenceScenario.NotificationsExpanded or UiReferenceScenario.NotificationDetails)
        {
            snapshot = BattlefieldHudCapture.State(snapshot, "Production");
            var experience = snapshot.PlayerExperience!.Value with
            { Alerts = (PlayerAlertState)31, Feedback = PlayerCommandFeedback.None with
                { Kind = PlayerCommandFeedbackKind.Construction, State = PlayerCommandFeedbackState.Rejected,
                    RejectedTargets = 1, ResolvedAtTick = snapshot.Tick } };
            var captured = new AlertLifecycleTracker().Capture(snapshot.SessionId, experience, []);
            var alerts = captured.Alerts.Select((alert, index) => index == 2 && state is not UiReferenceScenario.NotificationsCollapsed ? alert with
                { Label = "SUPPLY CRITICAL / Main Battle Tank formation: ammunition unavailable at the assigned depot. Restore the existing supply route before the next engagement." } : alert).ToArray();
            snapshot = new(snapshot.Tick, snapshot.TickDuration, snapshot.SimulationEntityCount, snapshot.Instances,
                snapshot.Intelligence, snapshot.SessionId, experience, playerActions: snapshot.PlayerActions,
                vfxMetrics: snapshot.VfxMetrics, operations: snapshot.Operations,
                alerts: new(snapshot.SessionId, snapshot.Tick, experience.Player, alerts));
            if (state != UiReferenceScenario.NotificationsExpanded) panel = default;
        }
        if (state is UiReferenceScenario.ProductionOverview or UiReferenceScenario.PolicyTemplates)
            snapshot = BattlefieldHudCapture.State(snapshot, state == UiReferenceScenario.ProductionOverview ? "Queues" : "Production");
        if (state is UiReferenceScenario.MatchReport or UiReferenceScenario.MatchReportLog)
        {
            MatchDebriefSummary report = UiReferenceView.Report(snapshot);
            var end = new SimulationTick(report.ObservedThroughTick);
            snapshot = new(end, snapshot.TickDuration, snapshot.SimulationEntityCount, snapshot.Instances, snapshot.Intelligence, snapshot.SessionId,
                snapshot.PlayerExperience!.Value with { Tick = end, MatchStatus = PlayerMatchStatus.Victory, Selection = PlayerSelectionSummary.Empty }) { MatchDebrief = report };
        }
        if (state >= UiReferenceScenario.SituationMap) panel = default;
        return (snapshot, panel);
    }

    internal static bool IsRules(UiReferenceScenario state) => state is >= UiReferenceScenario.OperationsRuleDraft and <= UiReferenceScenario.OperationsRuleManualOverride;

    internal static OperationsView RuleView(PresentationSnapshot snapshot, UiReferenceScenario state)
    {
        PlayerId owner = snapshot.PlayerExperience!.Value.Player;
        EntityId facility = snapshot.Operations!.Facilities[0].Entity;
        bool output = state is UiReferenceScenario.OperationsRuleManagedPause or UiReferenceScenario.OperationsRuleManualOverride;
        var definition = new OperationsRuleDefinition(7, owner, facility,
            output ? OperationsRuleTemplate.PauseUntilOutputAvailable : OperationsRuleTemplate.EnsureInputStockPolicy,
            output ? ResourceId.None : ResourceIds.FerrousOre, 0, 100, 150, LogisticsStockPriority.Normal, 20);
        EntityId managed = new(50001, 1);
        var observed = new OperationsRuleReadModel(definition, 4, true,
            state == UiReferenceScenario.OperationsRuleManualOverride ? OperationsRuleResult.ManualOverride :
            output ? OperationsRuleResult.Applied : OperationsRuleResult.WaitingForTrigger,
            snapshot.Tick, new SimulationTick(12), 1, false, output && state != UiReferenceScenario.OperationsRuleManualOverride ? managed : default)
        { AttemptCount = 1, LastAttempt = new SimulationTick(12) };
        bool draft = state == UiReferenceScenario.OperationsRuleDraft;
        var data = new OperationsRuleSelectionSnapshot(owner, facility, 1000, snapshot.TickDuration, RecipeIds.Steel,
            [new(ResourceIds.FerrousOre, "Ferrous Ore", 10, 0)], draft ? [] : [observed],
            [new(managed, RecipeIds.Steel, "Steel", ProductionPriority.Normal, ProductionRequestMode.Repeat, true, true)]);
        string feedback = state switch
        {
            UiReferenceScenario.OperationsRulePending => "PENDING / WAIT FOR AUTHORITATIVE RESULT",
            UiReferenceScenario.OperationsRuleRejected => "REVISION CHANGED / REVIEW CURRENT / APPLY AGAIN",
            UiReferenceScenario.OperationsRuleDraft => "LOCAL DRAFT / APPLY TO CREATE",
            _ => "RULE CHANGE CONFIRMED"
        };
        return new OperationsView(true, Session: snapshot.SessionId, Selected: facility)
        {
            RuleControls = new(true, data, definition, draft ? 0u : 4u, draft, true, state == UiReferenceScenario.OperationsRuleRejected,
                state == UiReferenceScenario.OperationsRulePending, output ? 4 : 0, 7, 0, feedback, draft ? null : observed)
        };
    }

    private static PresentationSnapshot CopyExperience(PresentationSnapshot s, PlayerExperienceSnapshot experience) =>
        new(s.Tick, s.TickDuration, s.SimulationEntityCount, s.Instances, s.Intelligence, s.SessionId, experience,
            playerActions: s.PlayerActions, vfxMetrics: s.VfxMetrics, alerts: s.Alerts, operations: s.Operations);

    internal static object[] Regions(byte[] rgba, int width, int height, FrontendGeometry? frontend, GameplayHudLayout hud, bool expanded = false)
    {
        var regions = new List<(string Name, float X, float Y, float Width, float Height)>();
        if (frontend is { } f)
        {
            Add("title", f.Title); Add("navigation", f.Navigation); Add("details", f.Details);
            Add("primary-action", f.PrimaryAction); Add("secondary-action", f.SecondaryAction); Add("feedback", f.Feedback);
            void Add(string name, FrontendRegion r) => regions.Add((name, r.X, r.Y, r.Width, r.Height));
        }
        else
        {
            Add("resources", hud.TopStatusBar);
            Add("alerts", hud.NotificationBounds(expanded)); Add("minimap", hud.Minimap);
            void Add(string name, HudRect r) => regions.Add((name, r.X, r.Y, r.Width, r.Height));
        }
        return regions.Select(r =>
        {
            int x = (int)MathF.Floor(r.X), y = (int)MathF.Floor(r.Y);
            int right = (int)MathF.Ceiling(r.X + r.Width), bottom = (int)MathF.Ceiling(r.Y + r.Height);
            if (x < 0 || y < 0 || right > width || bottom > height || right <= x || bottom <= y)
                throw new InvalidDataException($"UI region {r.Name} escapes native output.");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            bool nonuniform = false; var first = rgba.AsSpan((y * width + x) * 4, 4).ToArray();
            for (int row = y; row < bottom; row++)
            {
                var pixels = rgba.AsSpan((row * width + x) * 4, (right - x) * 4); hash.AppendData(pixels);
                for (int pixel = 0; pixel < pixels.Length; pixel += 4) nonuniform |= !pixels.Slice(pixel, 4).SequenceEqual(first);
            }
            return (object)new { name = r.Name, x, y, width = right - x, height = bottom - y,
                pixelSha256 = Convert.ToHexString(hash.GetHashAndReset()), nonuniform };
        }).ToArray();
    }
}
