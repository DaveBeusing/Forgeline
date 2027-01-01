using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

/// <summary>Everything besides the snapshot that the interface needs to draw one state of the catalog. Pictures and checks use the same.</summary>
internal readonly record struct UiReferenceView(RtsInformationLayerView Information, TacticalTargetingView Targeting, PreAlphaUxView Ux,
    HoverTooltipView Hover, OperationsView Operations, CombatGroupOverviewView Groups)
{
    internal static UiReferenceView Create(PresentationSnapshot snapshot, UiReferenceScenario state, in PlayerActionPanelView panel, in GameplayHudLayout layout,
        EntityId[] selected, Vector3 target)
    {
        int width = layout.ViewportWidth, height = layout.ViewportHeight;
        bool targets = state == UiReferenceScenario.Targeting;
        var information = RtsInformationLayerView.Empty with { SelectedEntities = selected, Cursor = targets ? RtsCursorKind.Attack : RtsCursorKind.Default,
            HasPointer = targets, PointerPosition = new(width * .5f, height * .5f) };
        if (state == UiReferenceScenario.SituationMap)
            information = information with { SituationMap = new(true, (SituationLayers)511, 0, true, new(width * .4f, height * .45f), 24) };
        var targeting = targets ? new TacticalTargetingView(TacticalTargetingMode.Attack, 2, 1, 1, 0)
            { HasPointerTarget = true, PointerTargetValid = true, PointerWorldTarget = target } : default;
        return new(information, targeting, CreateUx(snapshot, state, layout), CreateHover(snapshot, state, panel, layout), CreateOperations(snapshot, state), CreateGroups(snapshot, state, panel));
    }

    private static PreAlphaUxView CreateUx(PresentationSnapshot snapshot, UiReferenceScenario state, in GameplayHudLayout layout)
    {
        if (UiReferenceStates.IsOnboarding(state) || state is >= UiReferenceScenario.GroupRing and <= UiReferenceScenario.GroupRingStatus)
            return default(PreAlphaUxView) with { ShowOnboarding = true, Guidance = new EarlyGameGuidanceController().Update(snapshot, true, layout: layout),
                Onboarding = OnboardingPresentation.Resolve(layout, UiReferenceStates.OnboardingCollapse(state), detailed: true) };
        return state switch
        {
            UiReferenceScenario.PlanningPause => default(PreAlphaUxView) with { PlanningPause = true, PlannedOrders = 3, GameSpeed = new(true, 2, 1.4, 1) },
            UiReferenceScenario.MatchReport or UiReferenceScenario.MatchReportLog => default(PreAlphaUxView) with
                { Debrief = new MatchDebriefView(true, snapshot.SessionId, Log: state == UiReferenceScenario.MatchReportLog) },
            _ => default
        };
    }

    private static HoverTooltipView CreateHover(PresentationSnapshot snapshot, UiReferenceScenario state, in PlayerActionPanelView panel, in GameplayHudLayout layout)
    {
        (Vector2 place, int index) = state switch
        {
            UiReferenceScenario.GameplayTooltip => (new Vector2(layout.ViewportWidth * .65f, layout.ViewportHeight * .6f), 0),
            UiReferenceScenario.DockQueueTooltip or UiReferenceScenario.DockTechnologyTooltip or UiReferenceScenario.LogisticsPolicyTooltip =>
                (new Vector2(layout.ViewportWidth * .65f, layout.ViewportHeight * .45f), panel.SelectedIndex),
            UiReferenceScenario.RingTooltip when panel.Ring.Geometry.IsValid => (panel.Ring.Geometry.LabelCenter(0), 0),
            _ => (default, -1)
        };
        return index < 0 ? default : new(snapshot.SessionId, default, default, place, true, layout.ViewportWidth, layout.ViewportHeight, layout.Scale, panel.Mode, DockControl: 2, DockIndex: index);
    }

    private static OperationsView CreateOperations(PresentationSnapshot snapshot, UiReferenceScenario state)
    {
        if (UiReferenceStates.IsRules(state)) return UiReferenceStates.RuleView(snapshot, state);
        EntityId first = snapshot.Operations is { Facilities.Count: > 0 } data ? data.Facilities[0].Entity : default;
        var page = new OperationsView(true, Session: snapshot.SessionId, Selected: first);
        return state switch
        {
            UiReferenceScenario.NotificationDetails => new OperationsView(true, Session: snapshot.SessionId, Notifications: true),
            UiReferenceScenario.Operations or UiReferenceScenario.OperationsEmpty or UiReferenceScenario.OperationsMissing => page,
            UiReferenceScenario.ProductionOverview => page with { Production = new GlobalProductionView(Factory: first, Request: new(900, 1)) },
            UiReferenceScenario.PolicyTemplates => page with
            {
                TemplateControls = new(true, 0, new(PolicyTemplateKind.Stock, ResourceIds.Steel, default, 40, 80, 120, LogisticsStockPriority.Normal, true,
                    ProductionPriority.Normal, ProductionRequestMode.OneShot, default, 0, "Steel"), true, true, false, false, 0, 4, 0, "",
                    [new(first, "Vehicle Factory", "20 / 40 / 60", "40 / 80 / 120", "", "", null, PolicyTemplateRowState.Ready)], 0, true, true)
            },
            _ => default
        };
    }

    private static CombatGroupOverviewView CreateGroups(PresentationSnapshot snapshot, UiReferenceScenario state, in PlayerActionPanelView panel)
    {
        if (state == UiReferenceScenario.GroupSummary)
        {
            CombatGroupSummaryReadModel group = default(CombatGroupSummaryReadModel) with { Slot = 1, Label = "Armoured support", MemberCount = 3,
                IsActive = true, IsSelected = true, HasHealth = true, Health = .4, HasSupply = true, SupplyStatus = BattlefieldSupplyStatus.Critical, Fuel = .12, Ammunition = .08,
                HasReadiness = true, Readiness = .31, HasFormation = true, Formation = FormationTemplate.Wedge };
            return new([group, group with { Slot = 2, Label = "GROUP 2", MemberCount = 12, IsActive = false, IsSelected = false, Health = 1, Fuel = 1, Ammunition = 1, HasOrder = true, Order = CombatOrderKind.AttackMove }], []);
        }
        if ((state == UiReferenceScenario.SelectedGroup || panel.Ring.Group is not null) && SelectedCombatGroup.Resolve(snapshot) is { } members)
        {
            var units = new SelectionSet();
            units.Replace(members.EligibleEntities.ToArray());
            return new([], [], SelectedCombatGroup.Create(members, units));
        }
        return CombatGroupOverviewView.Empty;
    }

    /// <summary>An invented match of half an hour with three battles.</summary>
    internal static MatchDebriefSummary Report(PresentationSnapshot snapshot)
    {
        const ulong End = 36_000;
        MatchHistorySample[] samples = [.. Enumerable.Range(0, 60).Select(static i => new MatchHistorySample((ulong)i * End / 60, 400 + 30 * i + 60 * Math.Sin(i * .5), 420 + 34 * Math.Min(i, 34) - 26 * Math.Max(0, i - 34)))];
        var history = new MatchHistory(4096, 4096, samples,
            [new(MatchForceKind.Infantry, 14, 22), new(MatchForceKind.Tanks, 5, 11), new(MatchForceKind.Vehicles, 7, 8), new(MatchForceKind.Artillery, 1, 3), new(MatchForceKind.Trucks, 6, 2), new(MatchForceKind.Buildings, 3, 9)],
            [new(9_000, 10_800, 1_700, 2_300, 9, 7, 400, 500), new(18_000, 21_000, 2_100, 1_900, 14, 21, 800, 900), new(30_000, 34_000, 3_100, 900, 6, 24, 1_300, 500)],
            new(64, 21, 41_000, .12, .18, .05), new(70, 24, 45_000, .31, .27, .16))
        {
            Groups = [new(UnitGroup.Infantry, 14, 22, 2_140, 1_310), new(UnitGroup.LightVehicle, 5, 6, 1_020, 980), new(UnitGroup.Tank, 6, 14, 6_480, 4_050), new(UnitGroup.Transport, 7, 3, 0, 120),
                new(UnitGroup.AirDefence, 1, 2, 860, 1_240), new(UnitGroup.Drone, 9, 12, 740, 610), new(UnitGroup.Helicopter, 3, 2, 1_900, 2_300), new(UnitGroup.Aircraft, 1, 1, 1_450, 400), new(null, 3, 9, 300, 520)]
        };
        return new(MatchDebriefSummary.CurrentSchemaVersion, snapshot.SessionId.Value, snapshot.PlayerExperience!.Value.Player.Value, "reference", 20, 0, End, End,
            MatchDebriefOutcome.Victory, MatchDebriefReason.CommandCoreDestroyed, false,
            [new(4_000, MatchDebriefEventKind.ScoutProduced, 2, "Scout", null, MatchDebriefEvidence.First),
             new(12_000, MatchDebriefEventKind.WorkBlocked, 1, "Vehicle Factory", null, MatchDebriefEvidence.First),
             new(End, MatchDebriefEventKind.MatchEnded, 0, "PUBLIC MATCH RESULT", null, MatchDebriefEvidence.PublicResult)], null, history);
    }
}
