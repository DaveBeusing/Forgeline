using BenchmarkDotNet.Running;

namespace ForgeLine.Simulation.Benchmarks;

internal static class Program
{
    public static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--recovery-costs")
        {
            RecoveryMeasurements.Run(args[1]);
            return;
        }
        if (args.Length is >= 2 and <= 4 && args[0] == "--conveyor-measurements")
        {
            ConveyorMeasurements.Run(args[1],
                args.Length >= 3 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 512,
                args.Length == 4 ? int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : null);
            return;
        }
        if (args.Length == 2 && args[0] == "--vehicle-service")
        {
            VehicleServiceMeasurements.Run(args[1]);
            return;
        }
        if (args.Length is 2 or 3 && args[0] is "--scalability" or "--scalability-no-phase")
        {
            SimulationScalabilityMeasurements.Run(args[1], args.Length == 3 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 1024,
                phaseTiming: args[0] == "--scalability");
            return;
        }
        if (args.Length is >= 3 and <= 6 && args[0] == "--large-battle")
        {
            int Number(int index, int fallback) => args.Length > index
                ? int.Parse(args[index], System.Globalization.CultureInfo.InvariantCulture) : fallback;
            LargeBattleMeasurements.Run(args[1], args[2], unitsPerSide: Number(3, 500), ticks: Number(4, 36_000), workers: Number(5, 0));
            return;
        }
        if (args.Length is >= 3 and <= 7 && args[0] == "--dense-city")
        {
            int Number(int index, int fallback) => args.Length > index
                ? int.Parse(args[index], System.Globalization.CultureInfo.InvariantCulture) : fallback;
            DenseCityMeasurements.Run(args[1], args[2], buildings: Number(3, int.MaxValue), unitsPerSide: Number(4, 500), ticks: Number(5, 1_200), workers: Number(6, 0));
            return;
        }
        if (args.Length is >= 2 and <= 6 && args[0] == "--place-matches")
        {
            int Number(int index, int fallback) => args.Length > index
                ? int.Parse(args[index], System.Globalization.CultureInfo.InvariantCulture) : fallback;
            PlaceMatchMeasurements.Run(args[1], first: Number(2, 0), step: Number(3, 1), count: Number(4, int.MaxValue), ticks: Number(5, 72_000));
            return;
        }
        if (args.Length is >= 2 and <= 5 && args[0] == "--deposit-matches")
        {
            int Number(int index, int fallback) => args.Length > index
                ? int.Parse(args[index], System.Globalization.CultureInfo.InvariantCulture) : fallback;
            DepositMeasurements.Run(args[1], firstSeed: Number(2, 1), matches: Number(3, 1), ticks: Number(4, 108_000));
            return;
        }
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
    }
}

