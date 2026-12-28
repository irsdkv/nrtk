namespace Nrtk;

// One installed assembly with its communication endpoint and local state.
internal sealed partial class BattleUnit
{
    public readonly string Side;
    public readonly string Vehicle;
    public bool Present = true;
    // A reserve may never have arrived. Only actual departure leaves loose
    // equipment at its current field coordinates, including authored roots.
    public bool LeftLoose;
    public bool PartsOnMap => Present || LeftLoose;
    public bool Ready = true;
    public readonly Build Build;
    public string[] OnboardPrograms = [];
    public int ComputeCursor;
    public readonly AssemblyRuntime Assembly;
    public readonly Equipment Equipment;
    public readonly int InitialCharges;
    public readonly Mechanics Mechanics;
    public readonly Payload Payload;
    public bool Transmitting;
    public Func<BattleUnit, string?>? RemoteProblem;
    public readonly Dictionary<string, double> TerminalWatts = [];
    public Pose Pose;
    public double Z;
    public Transform3 Velocity;
    public Transform3 Position
    {
        get => new(Pose.Position.X, Pose.Position.Y, Z, Pose.Heading);
        set { Pose = new(new(value.X, value.Y), value.Yaw); Z = value.Z; }
    }
    public double Mass => Design.ReferenceKg + Design.LoadKg;
    public double Load => Design.CapacityKg > 0 ? (Design.LoadKg + MountedKg) / Design.CapacityKg : 0;

    public Transform3 World(string id) => Design.OnBoard(id)
        ? Position.Then(Design.PoseOf(id)) : Mechanics.World(Pose, id);

    public Obstacle[] Bodies() => Design.Parts.Where(p => Design.OnBoard(p.Id) || Design.Towed(p.Id))
        .Select(p => Obstacle.From(World(p.Id), p.Profile)).ToArray();

    public Point? Target;
    public ActionResult? Result;
    public string? SampleProblem;

    // Proposals are recalculated before every step and never persisted.
    public GroundStep Motion;
    public Trajectory Path;
    public double Watts;
    public PowerPlan Power = null!;
    public Mechanics.Stroke? Actuator;

    public BattleUnit(string side, Placement start, Build build, Terrain terrain)
    {
        Side = side;
        Vehicle = start.Vehicle;
        Build = build;
        Pose = start.Start;
        Launch.Mount = start.Mount;
        Z = GroundMotion.StandingHeight(Pose, terrain, build.Design);
        Assembly = AssemblyRuntime.Create(Vehicle, build);
        if (build.Flight == null && Design.Owner(FunctionKind.Drive) != null) Ground = GroundOrder.Stop;
        Payload = new(build.Effect, Design);
        Equipment = new(build, Assembly) { Operational = Payload.Operational };
        Mechanics = new(Assembly, Pose, terrain) { Operational = Payload.Operational, SupportZ = () => Z };
        if (start.Conditions.Length > 0 || start.Charges != null || start.PayloadCharges.Length > 0) Initialize(start);
        InitialCharges = Equipment.Charges;
    }

    private void Initialize(Placement placement)
    {
        var damage = Payload.Capture();
        var power = Equipment.Capture();
        var seen = new HashSet<string>();
        foreach (var entry in placement.Conditions)
        {
            if (entry == null || !seen.Add(entry.Part) || !damage.Parts.TryGetValue(entry.Part, out var health))
                throw new InvalidDataException($"Проверьте начальное состояние частей «{Vehicle}».");
            damage.Parts[entry.Part] = new(entry.Durability ?? health.Durability, entry.OutageUntilUs);
            var part = Design.Get(entry.Part).Profile;
            if (entry.EnergyUj != null && part.Kind != PartKind.Battery ||
                entry.FuelMl != null && part.Kind != PartKind.Generator)
                throw new InvalidDataException($"Проверьте вид источника «{Vehicle} · {entry.Part}».");
            if (entry.EnergyUj is decimal energy) power.RemainingUj[entry.Part] = energy;
            if (entry.FuelMl is decimal fuel)
            {
                var source = part.Power ?? PowerProfile.Standard(part.Kind, Build.Assembly);
                if (fuel < 0 || fuel > source.FuelMl)
                    throw new InvalidDataException($"Проверьте остаток топлива «{Vehicle} · {entry.Part}».");
                power.RemainingUj[entry.Part] = fuel * source.JoulesPerMl * 1_000_000m;
            }
        }
        Payload.Restore(damage, 0);
        Equipment.Initialize(power, placement);
    }

    public AssemblyDesign Design => Assembly.Design;
    public bool HasPayload => Equipment.Options.Any(p => Design.Installed(p.Part));
    public bool HasBattery => Design.Parts.Any(p => p.Profile.Kind == PartKind.Battery && Design.Installed(p.Id));

    public PowerPlan Allocate(bool? transmit = null, bool? driving = null)
    {
        // Mounts cannot nest. A preview uses exactly the same source limits
        // and sibling order as the carrier's committed power plan.
        string? fed = Launch.Mount?.Feed is { } feed && FeedCarrier?.Allocate().Feeds(Vehicle) == true ? feed.To : null;
        var power = Equipment.Plan(transmit ?? Transmitting, driving ?? DriveEnabled, Mechanics.Requests, TerminalWatts, fed);
        if (!Ready || Riders.Length == 0 || !Payload.Operational(Design.Root.Id)) return power;
        foreach (var child in Riders)
        {
            if (child.Launch.Mount is not { Feed: { } route } mount || !child.Ready ||
                !Design.Installed(route.From) || !child.Equipment.AcceptsFeed(route.To) ||
                // A simultaneous transmission or work load needs the full local path.
                child.TerminalWatts.ContainsKey(route.To) ||
                mount.Cradle is { } cradle && !CradleReady(cradle, power)) continue;
            power.Export(child.Vehicle, route.From, Design.PortOf(route.From, route.FromPort),
                child.Design.Get(route.To).Profile.Power!.DemandWatts);
        }
        return power;
    }

    private bool Online(string id, PowerPlan power, bool sensor = false) =>
        (sensor ? Design.SensorPosition(id) : Design.Installed(id)) && Equipment.HasSupply(id, power);

    // Continuous work needs an intact control and supply path. Starting a new
    // action also requires event resources, checked separately on admission.
    public bool Controlled(FunctionKind function, PowerPlan power, string? id = null) =>
        Ready && (id == null ? Design.Owner(function) : Design.Get(id)) is { } part &&
        part.Profile.Functions.Contains(function) && Payload.Operational(Design.Root.Id) && Online(part.Id, power) &&
        ControlProblem(part, power) == null;

    private string? ControlProblem(Part part, PowerPlan power, bool sensor = false)
    {
        if (Design.Owner(FunctionKind.Controller) is not { } controller ||
            !Equipment.Available(FunctionKind.Controller, controller.Id, null, power) || !power.Supplied(controller.Id))
            return "Контроллер недоступен";
        return Design.Linked(controller.Id, part.Id, Service.Control, id => Online(id, power, sensor))
            ? null : "Нет канала управления";
    }

    public string? SwitchSensor(SensorCommand order)
    {
        if (!Equipment.Cameras.Contains(order.Part)) return "Нет такого датчика";
        // Probe the active supply plan before turning a receiver back on. Only the
        // control path is needed to switch, the data path is checked when sampling.
        bool previous = Equipment.SensorEnabled(order.Part);
        if (order.Enabled) Equipment.SetSensor(order.Part, true);
        string? problem = ControlProblem(Design.Get(order.Part), Allocate(), sensor: true);
        Equipment.SetSensor(order.Part, problem == null ? order.Enabled : previous);
        if (problem == null && !order.Enabled) DiscardCaptures(order.Part);
        return problem;
    }

    public string? Unavailable(FunctionKind function, PowerPlan power)
    {
        if (!Ready) return "Машина не введена в работу";
        if (function == FunctionKind.Drive && !DriveEnabled) return "Привод выключен";
        if (function == FunctionKind.Radio) return RemoteProblem != null ? RemoteProblem(this) : RadioRates().Problem;
        if (function is not (FunctionKind.Camera or FunctionKind.Payload)) return DeviceProblem(function, power);
        string? first = null;
        foreach (var state in Devices(power, function))
        {
            if (state.Problem == null) return null;
            first ??= state.Problem;
        }
        return first ?? "Устройство не установлено";
    }

    public IEnumerable<DeviceStatus> Devices(PowerPlan power, FunctionKind? function = null)
    {
        if (function is null or FunctionKind.Camera)
            foreach (var id in Equipment.Cameras)
                yield return new(id, FunctionKind.Camera, null, 0, 0, DeviceProblem(FunctionKind.Camera, power, id),
                    Enabled: Equipment.SensorEnabled(id));
        if (function is null or FunctionKind.Payload)
            foreach (var option in Equipment.Options)
                yield return new(option.Part, FunctionKind.Payload, option.Effect.Load.Name,
                    Equipment.Stock(option), Payload.BusyUntil(option.Part),
                    DropBusy(option) ? "Сброс занят" : DeviceProblem(FunctionKind.Payload, power, option.Part, option),
                    option.Effect.Impact.WorkReachM,
                    Use: option.Effect.Delivery is { Mode: not DeliveryMode.Timed } delivery
                        ? new(delivery.Mode, delivery.DelayUs, option.ShotUj ?? Build.Assembly.ShotUj, delivery.ReachM)
                        : null);
    }

    public string? DeviceProblem(FunctionKind function, PowerPlan power, string? id = null, PayloadProfile? option = null)
    {
        if (!Ready) return "Машина не введена в работу";
        bool sensor = function == FunctionKind.Camera;
        if ((id == null ? Design.Owner(function) : Design.Get(id)) is not { } part ||
            !(sensor ? Design.SensorPosition(part.Id) : Design.Installed(part.Id)))
            return "Устройство не установлено";
        if (!Payload.Operational(Design.Root.Id) || !Payload.Operational(part.Id))
            return "Устройство выведено из строя";
        if (sensor && !Equipment.SensorEnabled(part.Id)) return "Датчик выключен";
        if (option?.Effect.Delivery.Mode == DeliveryMode.Drop &&
            (Velocity != default || Target != null || Launch.Occupied || Contact.Falling ||
                Flight is { Rolling: true } or { Airborne: true, Mode: not AirMode.Hover }))
            return "Для сброса остановитесь на опоре или зависните";
        if (option != null && Equipment.Stock(option) == 0)
            return "Заряды закончились";
        if (!Equipment.Available(function, part.Id, option, power) || !power.Supplied(part.Id))
            return "Нет питания";
        if (function == FunctionKind.Controller) return null;
        if (ControlProblem(part, power, sensor) is { } problem) return problem;
        if (function == FunctionKind.Camera &&
            !Design.Linked(part.Id, Design.Owner(FunctionKind.Controller)!.Id, Service.Data, node => Online(node, power, sensor)))
            return "Нет канала данных камеры";
        if (function == FunctionKind.Drive && power.DriveWatts <= Build.DriveFloorWatts)
            return "Не хватает мощности";
        return null;
    }

    public (double Command, double Reading, string? Problem) RadioRates()
    {
        var power = Allocate(transmit: true);
        if (DeviceProblem(FunctionKind.Radio, power) is { } problem) return (0, 0, problem);
        if (!power.Radio) return (0, 0, "Не хватает мощности передатчику");
        string radio = Design.Owner(FunctionKind.Radio)!.Id;
        string controller = Design.Owner(FunctionKind.Controller)!.Id;
        bool Active(string id) => Online(id, power);
        double command = VehicleLink.DataRate(Design, radio, controller, Active);
        double reading = VehicleLink.DataRate(Design, controller, radio, Active);
        // A one-way link still carries its surviving traffic. The two-way
        // radio function is only fully usable when both paths are live.
        return (command, reading, command == 0 ? "Нет канала данных для команд" :
            reading == 0 ? "Нет канала данных для телеметрии" : null);
    }

    public Machine Inspect()
    {
        var power = Allocate();
        return new(Vehicle, Side, Pose, Equipment.EnergyUj, Equipment.Charges,
            Unavailable(FunctionKind.Drive, power) == null, Unavailable(FunctionKind.Camera, power) == null,
            Unavailable(FunctionKind.Payload, power) == null, Payload.Durability, HasBattery, HasPayload, Z, Design.Root.Profile.Skin, Build.Flight?.Wing != null)
        {
            Ground = Ground, Flight = Nrtk.Flight.Inspect(this),
            Guidance = Flight is { Passive: false } request ? request.Target : Target
        };
    }
}
