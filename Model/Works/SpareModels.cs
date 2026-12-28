namespace Nrtk;

public sealed partial record Catalog
{
    // Keep the build that defined each spare even when no vehicle uses that revision any more.
    public Catalog ForScenario(Scenario scenario)
    {
        var used = scenario.Vehicles.Select(v => Builds.SingleOrDefault(b => b.Id == v.BuildId && b.Version == v.Version)
            ?? throw new InvalidDataException($"Не найдена версия сборки для «{v.Vehicle}»."));
        var models = scenario.Stock.Where(i => i.Spare != null).Select(i => i.Spare!.Model).ToHashSet();
        var sources = Builds.Where(b => b.Design.Parts.Any(p => models.Contains(WorkOrder.Model(b, p.Id))));
        return this with { Builds = [.. used.Concat(sources).DistinctBy(b => (b.Id, b.Version))] };
    }

    internal (Build Build, Part Part)? Source(string model)
    {
        foreach (var b in Builds)
        {
            if (!model.StartsWith(WorkOrder.Model(b, ""), StringComparison.Ordinal)) continue;
            foreach (var p in b.Design.Parts)
                if (WorkOrder.Model(b, p.Id) == model) return (b, p);
        }
        return null;
    }

    internal bool Interchangeable(string first, string second)
    {
        if (first == second) return true;
        if (Source(first) is not { } a || Source(second) is not { } b ||
            !WorkOrder.MountAllows(a.Build, a.Part, WorkKind.Replace) ||
            !WorkOrder.MountAllows(b.Build, b.Part, WorkKind.Replace)) return false;

        // Intake rules stay with the receiving build. Compare arrays structurally,
        // including all service and capacity limits of each port.
        static PartProfile Hardware(Build build, PartProfile p) => p with
        {
            Name = "", Skin = "", Version = 1, Ports = Array.Empty<Port>(), Functions = Array.Empty<FunctionKind>(),
            Control = "", Maintenance = "", InstallOnIntake = false, ChargeOnIntake = false, InspectOnIntake = false,
            Power = p.Power ?? PowerProfile.Standard(p.Kind, build.Assembly),
            Resistance = p.Resistance with
            {
                PulseArmor = p.Resistance.ArmorFor(MaterialClass.Pulse),
                FragmentArmor = p.Resistance.ArmorFor(MaterialClass.Fragment)
            }
        };
        var x = a.Part.Profile;
        var y = b.Part.Profile;
        if (Hardware(a.Build, x) != Hardware(b.Build, y) || !x.Functions.ToHashSet().SetEquals(y.Functions) ||
            x.Ports.Length != y.Ports.Length) return false;
        foreach (var port in x.Ports)
        {
            var other = y.Ports.FirstOrDefault(p => p.Id == port.Id);
            if (other == null || port != other with { Services = port.Services } ||
                !port.Services.ToHashSet().SetEquals(other.Services)) return false;
        }

        // Some functions are configured on the build, outside of PartProfile.
        static IEnumerable<SensorProfile> Sensors(Build build, Part part) =>
            build.Sensors.Where(s => build.SensorPart(s) == part.Id)
                .Select(s => PartSnapshot.CaptureSensor(s, build.Camera) with
                {
                    Automatic = s.EffectiveProcessing,
                    Band = s.Active || s.Channel == SensorChannel.Radio ? s.Band : 1
                });
        static IEnumerable<PayloadProfile> Loads(Build build, Part part) =>
            build.PayloadOptions().Where(p => p.Part == part.Id)
                .Select(p => p with { Part = "", ShotUj = p.ShotUj ?? build.Assembly.ShotUj });

        static (double, int, double, double?) Radio(SignatureProfile s) => (s.Radio, s.Band, s.Resistance, s.RangeM);

        static DriveProfile Drive(DriveProfile d) => d with
        {
            FullSpeedMps = d.FullSpeedMps ?? d.SpeedMps,
            FullJoulesPerMeter = d.FullJoulesPerMeter ?? d.JoulesPerMeter,
            FullFreeFallMps = d.FullFreeFallMps ?? d.FreeFallMps
        };

        // A generic module may provide several functions on the same physical part.
        return x.Functions.All(function => function switch
        {
            FunctionKind.Camera => a.Build.Assembly.SampleUj == b.Build.Assembly.SampleUj &&
                Sensors(a.Build, a.Part).SequenceEqual(Sensors(b.Build, b.Part)),
            FunctionKind.Payload => Loads(a.Build, a.Part).SequenceEqual(Loads(b.Build, b.Part)),
            FunctionKind.Radio => a.Build.Radio == b.Build.Radio && Radio(a.Build.Signature) == Radio(b.Build.Signature) &&
                a.Build.Assembly.TransmitWatts == b.Build.Assembly.TransmitWatts,
            FunctionKind.Drive => Drive(a.Build.Drive) == Drive(b.Build.Drive) && a.Build.Flight == b.Build.Flight,
            FunctionKind.Controller => a.Build.ComputeSlots == b.Build.ComputeSlots &&
                a.Build.Navigation == b.Build.Navigation &&
                a.Build.Camera.NavigationErrorMeters == b.Build.Camera.NavigationErrorMeters,
            _ => false
        });
    }
}
