using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>The lessons about transport, air defence, drones and aircraft.</summary>
public static partial class PracticeLessons
{
    public const string TransportKey = "practice.transport-assault.v1";
    public const string AirDefenceKey = "practice.air-defence-drones.v1";
    public const string FlightKey = "practice.helicopters-flights.v1";

    /// <summary>The middle of the map, where the targets of these lessons are.</summary>
    internal static readonly Vector3 TrainingArea = new(1020, 0, 1536);

    /// <summary>Near the training area in every lesson.</summary>
    internal const float NearMeters = 160;

    private static SkirmishStartingStock FlightStock => SkirmishStartingStock.Standard with { Steel = 2_600, Electronics = 1_500 };

    private static PracticeLesson TransportLesson => new(TransportKey, "Practice: Transport & Assault", Array.AsReadOnly(new[]
    {
        new PracticeObjective(PracticeGoal.Board, "GET THE SQUAD INTO THE TRUCK", "Select the Assault Squad and right-click the Troop Truck.", "The squad has to sit in the truck. An order alone does not count."),
        new PracticeObjective(PracticeGoal.Carry, "DRIVE THEM TO THE TRAINING AREA", "Drive the loaded truck east to X 1020, Z 1536.", "The truck has to be within 160 metres of the target with the squad inside."),
        new PracticeObjective(PracticeGoal.GetOut, "LET THEM GET OUT", "Choose Get out there in the ring of the truck.", "The squad has to stand on the ground near the target."),
        new PracticeObjective(PracticeGoal.Assault, "ATTACK FROM CLOSE RANGE", "Send the Assault Squad close to the enemy squad.", "Only damage by the Assault Squad counts. The training opponent does not fire.")
    }));

    private static PracticeLesson AirDefenceLesson => new(AirDefenceKey, "Practice: Air Defence & Drones", Array.AsReadOnly(new[]
    {
        new PracticeObjective(PracticeGoal.DroneOut, "START A DRONE", "Select the Recon Team and choose Send drone in its ring.", "The drone has to be in the air and 100 metres away from its team."),
        new PracticeObjective(PracticeGoal.FindHelicopter, "FIND THE HELICOPTER", "Send the drone to X 1020, Z 1536.", "Your side has to identify the enemy helicopter with its own sensors."),
        new PracticeObjective(PracticeGoal.JamDrone, "JAM THE ENEMY DRONE", "Drive the Jamming Vehicle close to the enemy drone, stop, and switch it on.", "The enemy drone has to lose its link. The vehicle jams only while it stands."),
        new PracticeObjective(PracticeGoal.HitHelicopter, "HIT THE HELICOPTER", "Bring the Air-Defence Team and the Flak Tank into range.", "Only damage to the enemy helicopter counts. It does not fire.")
    }));

    private static PracticeLesson FlightLesson => new(FlightKey, "Practice: Helicopters & Flights", Array.AsReadOnly(new[]
    {
        new PracticeObjective(PracticeGoal.Fly, "FLY THE GUNSHIP", "Select the Gunship and right-click east of the base.", "It has to be 200 metres away from its start."),
        new PracticeObjective(PracticeGoal.GunshipHit, "FIRE ON THE TANKS", "Fly towards X 1020, Z 1536 and right-click a tank with the Gunship.", "Only damage by the Gunship counts. The training opponent does not fire."),
        new PracticeObjective(PracticeGoal.PadService, "LAND FOR FUEL AND AMMUNITION", "Select the Gunship and request supplies.", "It has to be served on your own pad after its attack. The setup builds the pad from the starting stock."),
        new PracticeObjective(PracticeGoal.FlightHit, "ORDER AN AIR STRIKE", "Select the Ground-Attack Aircraft, choose Strike in its ring and click a tank.", "Only damage by the aircraft counts. It starts from the airfield that the setup builds.")
    }));

    private static IEnumerable<EntityId> CreateArms(PracticeLesson lesson, EntityRegistry entities, UnitFactory factory, BattlefieldStartPosition start, MatchContent content)
    {
        bool own = start.Player.Value == 1;
        if (lesson.Key == TransportKey && own)
            return [Create(UnitIds.TroopTruck, start.Position + new Vector3(30, 0, -40)), Create(UnitIds.AssaultSquad, start.Position + new Vector3(50, 0, -25))];
        if (lesson.Key == TransportKey) return [Target(UnitIds.RifleSquad, TrainingArea)];
        if (lesson.Key == AirDefenceKey && own)
            return [Create(UnitIds.ReconTeam, start.Position + new Vector3(50, 0, -25)), Create(UnitIds.JammingVehicle, start.Position + new Vector3(30, 0, -40)),
                Create(UnitIds.FlakTank, start.Position + new Vector3(30, 0, -60)), Create(UnitIds.AirDefenceTeam, start.Position + new Vector3(50, 0, -50))];
        if (lesson.Key == AirDefenceKey) return [Target(UnitIds.TransportHelicopter, TrainingArea), Target(UnitIds.ReconTeam, TrainingArea + new Vector3(260, 0, 0))];
        if (lesson.Key != FlightKey) return [];
        if (!own) return [Target(UnitIds.AssaultTank, TrainingArea), Target(UnitIds.AssaultTank, TrainingArea + new Vector3(0, 0, 22)), Target(UnitIds.AssaultTank, TrainingArea + new Vector3(22, 0, 11))];
        // The lesson is about flying. The research for the pad and the field is done.
        foreach ((TechnologyId technology, TechnologyCapabilityId capability) in new[] { (TechnologyIds.RotorFlight, TechnologyCapabilityIds.RotorFlight), (TechnologyIds.JetPower, TechnologyCapabilityIds.JetPower) })
        {
            entities.AddComponent(entities.CreateEntity(), new CompletedTechnology(start.Player, technology, SimulationTick.Zero));
            entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(start.Player, capability, technology, SimulationTick.Zero));
        }

        return [Create(UnitIds.Gunship, start.Position + new Vector3(40, 0, -60)), Create(UnitIds.GroundAttackAircraft, start.Position + new Vector3(-60, 0, -60))];

        EntityId Create(UnitId unit, Vector3 place) => factory.Create(content.Units[unit], place, start.Player);

        EntityId Target(UnitId unit, Vector3 place)
        {
            EntityId target = Create(unit, place);
            entities.SetComponent(target, new FirePolicyState(FirePolicy.HoldFire));
            entities.SetComponent(target, new AutoTargetState(false));
            return target;
        }
    }
}
