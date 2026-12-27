namespace Nrtk;

public sealed record BatteryProfile(long CapacityUj, int OutputWatts);

public sealed record AssemblyProfile(
    BatteryProfile Battery, int TransmitWatts, long SampleUj, long ShotUj, int Charges)
{
    public void Validate(bool fixedBattery = true)
    {
        if (Battery is null || Battery.CapacityUj <= 0 || Battery.OutputWatts <= 0)
            throw new ArgumentException("Ёмкость и мощность батареи должны быть положительными.");
        if (TransmitWatts <= 0)
            throw new ArgumentException("Мощность передатчика должна быть положительной.");
        if (fixedBattery && TransmitWatts > Battery.OutputWatts)
            throw new ArgumentException("Мощность передатчика превышает мощность батареи.");
        if (SampleUj <= 0 || ShotUj <= 0 || Charges < 0)
            throw new ArgumentException("Расход энергии должен быть положительным, число зарядов — неотрицательным.");
    }
}

public sealed partial record PartProfile
{
    public PowerProfile? Power { get; init; }
}

public sealed record PowerProfile(long CapacityUj = 0, int OutputWatts = 0, decimal FuelMl = 0,
    int JoulesPerMl = 0, int IdleWatts = 0, int ChargeWatts = 0, int EfficiencyPercent = 100,
    int Priority = 0, int DemandWatts = 0)
{
    public static PowerProfile Standard(PartKind kind, AssemblyProfile assembly) => kind switch
    {
        PartKind.Battery => new(assembly.Battery.CapacityUj, assembly.Battery.OutputWatts,
            ChargeWatts: 50, Priority: 20),
        PartKind.Generator => new(OutputWatts: 120, FuelMl: 20, JoulesPerMl: 100, IdleWatts: 5),
        PartKind.Converter => new(OutputWatts: 100, EfficiencyPercent: 90),
        PartKind.Drive => new(Priority: 10),
        _ => new()
    };

    internal decimal InitialUj => CapacityUj + FuelMl * JoulesPerMl * 1_000_000m;

    internal void Validate(Part part)
    {
        var kind = part.Profile.Kind;
        if (OutputWatts < 0 || EfficiencyPercent is < 1 or > 100 || FuelMl is < 0 or > 1_000_000 ||
            IdleWatts < 0 || ChargeWatts < 0 || DemandWatts < 0 ||
            (kind == PartKind.Battery ? CapacityUj <= 0 : CapacityUj != 0 || ChargeWatts != 0) ||
            (kind == PartKind.Generator ? JoulesPerMl <= 0 : JoulesPerMl != 0 || FuelMl != 0 || IdleWatts != 0) ||
            (kind is PartKind.Battery or PartKind.Generator or PartKind.Converter) != (OutputWatts > 0) ||
            kind is not (PartKind.Battery or PartKind.Converter) && EfficiencyPercent != 100 ||
            kind is not (PartKind.Controller or PartKind.Camera or PartKind.Payload or PartKind.Module)
                && DemandWatts != 0)
            throw new ArgumentException($"Проверьте параметры питания устройства «{part.Id}».");
    }
}

public sealed record SourceState(string Id, decimal EnergyUj, decimal FuelMl, bool Running);
public sealed record EquipmentState(int Charges, bool ExternalPower,
    Dictionary<string, decimal> RemainingUj, FunctionKind[] Disabled);

public sealed class Equipment
{
    private readonly HashSet<FunctionKind> disabled = [];
    private readonly Dictionary<string, PowerProfile> profiles;
    private readonly string[] consumers;
    private readonly Build? build;
    // A generator stores its unspent fuel in equivalent µJ, including idle cost.
    // This avoids repeated rounding to/from ml across steps and checkpoints.
    private readonly Dictionary<string, decimal> remaining = [];
    internal readonly HashSet<string> PausedChargers = [];
    internal decimal StoredUj(string id) => remaining.GetValueOrDefault(id);
    internal bool Full(string id) => remaining[id] == profiles[id].CapacityUj;

    public AssemblyProfile Profile { get; }
    public AssemblyRuntime Assembly { get; set; }
    public Func<string, bool> Operational { get; set; } = _ => true;
    public int Charges { get; private set; }
    public bool ExternalPower { get; private set; } = true;
    public long EnergyUj => (long)remaining.Where(p => profiles[p.Key].CapacityUj > 0 &&
        Assembly.Design.Installed(p.Key)).Sum(p => p.Value);

    public Equipment(AssemblyProfile profile) : this(profile, new("", AssemblyDesign.Standard()), null) { }
    public Equipment(Build build, AssemblyRuntime assembly) : this(build.Assembly, assembly, build) { }

    private Equipment(AssemblyProfile profile, AssemblyRuntime assembly, Build? build)
    {
        profile.Validate(fixedBattery: build == null);
        Profile = profile;
        Charges = profile.Charges;
        Assembly = assembly;
        this.build = build;
        profiles = assembly.Design.Parts.ToDictionary(p => p.Id, p => p.Profile.Power ??
            PowerProfile.Standard(p.Profile.Kind, profile));
        consumers = profiles.Keys.OrderBy(id => profiles[id].Priority).ThenBy(id => id, StringComparer.Ordinal).ToArray();
        foreach (var part in assembly.Design.Parts)
            if (part.Profile.Kind is PartKind.Battery or PartKind.Generator)
                remaining.Add(part.Id, profiles[part.Id].InitialUj);
    }

    public static void Validate(Build build)
    {
        var design = build.Design;
        decimal total = 0;
        foreach (var part in design.Parts)
        {
            var profile = part.Profile.Power ?? PowerProfile.Standard(part.Profile.Kind, build.Assembly);
            profile.Validate(part);
            total += profile.CapacityUj;
        }
        if (total > long.MaxValue)
            throw new ArgumentException("Суммарная ёмкость батарей превышает предел учёта энергии.");
        var inputs = new Dictionary<string, Connection>();
        foreach (var link in design.Connections.Where(c => c.Service == Service.Power))
        {
            if (!inputs.TryAdd(link.To, link))
                throw new ArgumentException($"Выберите один путь питания для «{link.To}».");
            if (design.Get(link.From).Profile.Kind is not (PartKind.Generator or PartKind.Converter or PartKind.Battery) ||
                design.Get(link.To).Profile.Kind == PartKind.Generator)
                throw new ArgumentException($"Неверное направление питания «{link.From}» → «{link.To}».");
        }
        // A bidirectional socket selects one direction for this wiring, even with several slots.
        foreach (var output in inputs.Values)
            if (inputs.TryGetValue(output.From, out var input) && input.ToPort == output.FromPort)
                throw new ArgumentException($"Для приёма и выдачи питания «{output.From}/{output.FromPort}» нужны разные точки.");
        foreach (var id in inputs.Keys)
        {
            var visited = new HashSet<string> { id };
            string node = id;
            double efficiency = 1;
            while (inputs.TryGetValue(node, out var link))
            {
                node = link.From;
                if (!visited.Add(node))
                    throw new ArgumentException($"Цикл питания у «{node}».");
                var upstream = design.Get(node).Profile;
                efficiency *= link.Efficiency;
                if (upstream.Kind == PartKind.Battery && design.Get(id).Profile.Kind == PartKind.Battery)
                    throw new ArgumentException($"Для зарядки «{id}» нужен генератор.");
                if (upstream.Kind == PartKind.Converter)
                    efficiency *= (upstream.Power ?? PowerProfile.Standard(upstream.Kind, build.Assembly))
                        .EfficiencyPercent / 100d;
                if (efficiency < 1e-9)
                    throw new ArgumentException($"Потери на пути к «{id}» превышают точность модели.");
                if (upstream.Kind == PartKind.Battery) break;
            }
        }
    }

    private bool Running(string id) => remaining[id] > 0 && Operational(id) &&
        (profiles[id].CapacityUj > 0 || ExternalPower &&
            Assembly.Design.Connections.Any(c => c.Service == Service.Power && c.From == id));

    public IReadOnlyList<SourceState> Sources => remaining.Select(pair =>
    {
        string id = pair.Key;
        var profile = profiles[id];
        return profile.CapacityUj > 0
            ? new SourceState(id, pair.Value, 0, Running(id))
            : new SourceState(id, 0, pair.Value / (profile.JoulesPerMl * 1_000_000m), Running(id));
    }).ToArray();

    // The delivery is counted in whole items or ml. Part order breaks ties
    // between compatible generators. Never round away existing fractional fuel.
    internal int Refill(StockKind kind, int available, out string blocked)
    {
        if (kind == StockKind.Light)
        {
            blocked = "Осветительное устройство недоступно";
            if (Owner(FunctionKind.Payload) == null) return 0;
            int accepted = Math.Min(available, Profile.Charges - Charges);
            Charges += accepted;
            blocked = "Нет места для осветительных средств";
            return accepted;
        }

        blocked = "Генератор выключен или недоступен";
        if (!ExternalPower || !Operational(Assembly.Design.Root.Id)) return 0;
        int loaded = 0;
        foreach (var part in Assembly.Design.Parts)
        {
            string id = part.Id;
            if (part.Profile.Kind != PartKind.Generator || part.Cargo || !Operational(id)) continue;
            blocked = "В баке нет места для целого миллилитра";
            var profile = profiles[id];
            decimal perMl = profile.JoulesPerMl * 1_000_000m;
            int room = (int)((profile.InitialUj - remaining[id]) / perMl);
            int amount = Math.Min(available - loaded, room);
            remaining[id] += amount * perMl;
            loaded += amount;
            if (loaded == available) break;
        }
        return loaded;
    }

    public void SetExternalPower(bool enabled) => ExternalPower = enabled;
    public bool Disable(FunctionKind function) => disabled.Add(function);

    public EquipmentState Capture() => new(Charges, ExternalPower, new(remaining), [.. disabled]);

    public void Restore(EquipmentState state)
    {
        if (state.Charges < 0 || state.Charges > Profile.Charges ||
            state.RemainingUj.Count != remaining.Count ||
            remaining.Keys.Any(id => !state.RemainingUj.TryGetValue(id, out var value) ||
                value < 0 || value > profiles[id].InitialUj) || state.Disabled.Any(f => !Enum.IsDefined(f)))
            throw new InvalidDataException("Некорректные остатки или состояния оборудования.");
        foreach (var (id, value) in state.RemainingUj) remaining[id] = value;
        Charges = state.Charges;
        ExternalPower = state.ExternalPower;
        disabled.Clear();
        disabled.UnionWith(state.Disabled);
    }

    private Part? Owner(FunctionKind function)
    {
        var design = Assembly.Design;
        var owner = design.Owner(function);
        return owner != null && !disabled.Contains(function) && Operational(design.Root.Id) &&
            design.Installed(owner.Id) && Operational(owner.Id) ? owner : null;
    }

    private PowerPath? Path(string id) => PowerPath.Find(Assembly.Design, id, profiles, Operational, Running);

    // A passive junction can relay without power. A device with an input still needs
    // a live source even when it has no continuous standby draw.
    public bool HasSupply(string id, PowerPlan plan)
    {
        if (remaining.ContainsKey(id)) return Running(id);
        if (!Operational(id) || !plan.Supplied(id)) return false;
        var part = Assembly.Design.Get(id).Profile;
        bool passive = part.Functions.Length == 0 && part.Joint == null &&
            !part.Ports.Any(p => p.Direction != PortDirection.Out && p.Services.Contains(Service.Power));
        return passive || Path(id) != null;
    }

    // Samples and shots are discrete events. No continuous rate is inferred from their cost.
    private bool Check(FunctionKind function, bool spend)
    {
        if (Owner(function) is not { } part || function == FunctionKind.Payload && Charges == 0 ||
            Path(part.Id) is not { } path)
            return false;
        long cost = function switch
        {
            FunctionKind.Camera => Profile.SampleUj,
            FunctionKind.Payload => Profile.ShotUj,
            _ => 0
        };
        decimal debit = cost / path.Efficiency;
        double watts = function == FunctionKind.Radio ? Profile.TransmitWatts : profiles[part.Id].DemandWatts;
        if (remaining[path.Source] < debit || path.Limit(null) < watts)
            return false;
        if (spend)
        {
            remaining[path.Source] -= debit;
            if (function == FunctionKind.Payload) Charges--;
        }
        return true;
    }

    // Local readiness and event debits only. The episode admits work against its current
    // PowerPlan first, including shared standby loads and the drive's idle threshold.
    public bool Available(FunctionKind function) => Check(function, false);
    public bool TrySample() => Check(FunctionKind.Camera, true);
    public bool TryFire() => Check(FunctionKind.Payload, true);

    public PowerPlan Plan(bool transmitting, bool driving, IReadOnlyDictionary<string, double>? mechanicalWatts = null,
        IReadOnlyDictionary<string, double>? terminalWatts = null)
    {
        var plan = new PowerPlan(remaining, profiles);
        foreach (string id in remaining.Keys)
            if (Running(id)) plan.Idle(id, profiles[id].IdleWatts);
        var motor = driving ? Owner(FunctionKind.Drive) : null;
        var radio = transmitting ? Owner(FunctionKind.Radio) : null;
        var controller = mechanicalWatts?.Count > 0 && Available(FunctionKind.Controller)
            ? Owner(FunctionKind.Controller) : null;
        foreach (string id in consumers)
        {
            var profile = profiles[id];
            double demand = controller != null && mechanicalWatts!.TryGetValue(id, out double watts)
                ? watts : profile.DemandWatts;
            // A remote transmitter or deployment job draws in addition to standby.
            demand += terminalWatts?.GetValueOrDefault(id) ?? 0;
            bool traction = id == motor?.Id, tx = id == radio?.Id;
            if (!traction && !tx && demand == 0 && profile.ChargeWatts == 0) continue;
            if (!Operational(id) || Path(id) is not { } path) continue;
            if (demand > 0 && !plan.Supply(id, path, demand)) continue;
            if (tx) plan.Transmit(path, Profile.TransmitWatts);
            if (traction) plan.Drive(path, build?.Drive.MaxWatts ?? Profile.Battery.OutputWatts, build?.DriveFloorWatts ?? 0);
            if (profile.ChargeWatts > 0 && !PausedChargers.Contains(id)) plan.Charge(id, path);
        }
        // A stalled control path holds the mechanism without spending its allocation.
        bool Online(string id) => Assembly.Design.Installed(id) && HasSupply(id, plan);
        if (controller != null && mechanicalWatts!.Keys.Any(id => plan.HasPower(id) &&
            !Assembly.Design.Linked(controller.Id, id, Service.Control, Online)))
            return Plan(transmitting, driving, terminalWatts: terminalWatts);
        return plan;
    }

    // Direct load API for the fixed single-battery fixture.
    public int RadioWatts(bool transmitting) =>
        transmitting && Available(FunctionKind.Radio) ? Profile.TransmitWatts : 0;

    public double DriveLimitWatts(int radioWatts) =>
        Available(FunctionKind.Drive) ? Profile.Battery.OutputWatts - radioWatts : 0;

    public long LimitInterval(long intervalUs, double totalWatts)
    {
        if (build != null) throw new InvalidOperationException("Для сборки нужен план питания.");
        ArgumentOutOfRangeException.ThrowIfNegative(intervalUs);
        if (!double.IsFinite(totalWatts) || totalWatts < 0 || totalWatts > Profile.Battery.OutputWatts)
            throw new ArgumentOutOfRangeException(nameof(totalWatts));
        return PowerPlan.Until(intervalUs, remaining["battery"], (decimal)totalWatts);
    }

    public void Consume(long elapsedUs, double totalWatts)
    {
        if (LimitInterval(elapsedUs, totalWatts) < elapsedUs)
            throw new ArgumentOutOfRangeException(nameof(elapsedUs), "Interval crosses battery exhaustion.");
        remaining["battery"] = Math.Max(0, remaining["battery"] - elapsedUs * (decimal)totalWatts);
    }
}
