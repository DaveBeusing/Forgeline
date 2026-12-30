using ForgeLine.Input;

namespace ForgeLine.Presentation;

internal readonly record struct GuidanceStep(string Key, PlayerGuidanceMilestone Milestone, string Objective, GameplayAction Action)
{
    internal string Context => HudText.Get("Guide." + Key);
}

internal static class EarlyGameGuidanceCatalog
{
    internal static readonly GuidanceStep[] Steps =
    [
        new("starting-base", PlayerGuidanceMilestone.CommandCore, "UNDERSTAND YOUR STARTING BASE", GameplayAction.Build),
        new("power", PlayerGuidanceMilestone.Power, "ESTABLISH POWER", GameplayAction.Build),
        new("ore-extraction", PlayerGuidanceMilestone.FerrousExtraction, "EXTRACT FERROUS ORE", GameplayAction.Build),
        new("smelter", PlayerGuidanceMilestone.Smelter, "BUILD YOUR SMELTER", GameplayAction.Build),
        new("smelter-policy", PlayerGuidanceMilestone.OrePolicy, "SUPPLY YOUR SMELTER", GameplayAction.Logistics),
        new("ore-delivery", PlayerGuidanceMilestone.OreDelivered, "FOLLOW THE ORE DELIVERY", GameplayAction.Logistics),
        new("steel", PlayerGuidanceMilestone.SteelProcessing, "PRODUCE STEEL AUTOMATICALLY", GameplayAction.Logistics),
        new("factory", PlayerGuidanceMilestone.VehicleFactory, "BUILD VEHICLE FACTORY", GameplayAction.Build),
        new("factory-inputs", PlayerGuidanceMilestone.FactoryInputs, "PREPARE VEHICLE INPUTS", GameplayAction.Logistics),
        new("scout", PlayerGuidanceMilestone.Scout, "PRODUCE A SCOUT VEHICLE", GameplayAction.Units),
        new("belt-production", PlayerGuidanceMilestone.ConveyorDelivery | PlayerGuidanceMilestone.ProductionOutput, "CONNECT BASE PRODUCTION", GameplayAction.Build),
        new("research", PlayerGuidanceMilestone.ResearchCompleted, "CHOOSE A PAID RESEARCH INVESTMENT", GameplayAction.Technology),
        new("truck-roles", PlayerGuidanceMilestone.None, "UNDERSTAND YOUR TWO TRUCK ROLES", GameplayAction.Supply),
        new("depot", PlayerGuidanceMilestone.SupplyDepot | PlayerGuidanceMilestone.DepotFuelDelivered | PlayerGuidanceMilestone.DepotAmmunitionDelivered, "BUILD AND STOCK A SUPPLY DEPOT", GameplayAction.Build),
        new("supply-truck", PlayerGuidanceMilestone.SupplyTruckProduced, "PRODUCE A SUPPLY TRUCK", GameplayAction.Units),
        new("mobile-loading", PlayerGuidanceMilestone.SupplyTruckLoaded, "LOAD AND DELIVER FIELD SUPPLY", GameplayAction.Supply),
        new("field-supply", PlayerGuidanceMilestone.FieldSupplied, "RESUPPLY YOUR FORCES", GameplayAction.Supply),
        new("recovery", PlayerGuidanceMilestone.DisruptionResolved, "RECOVER A BLOCKED CHAIN", GameplayAction.Logistics),
        new("contact", PlayerGuidanceMilestone.OpponentContact, "SCOUT THE OPPONENT", GameplayAction.Combat),
        new("victory", PlayerGuidanceMilestone.None, "CONTINUE YOUR MATCH", GameplayAction.Combat),
    ];
}
