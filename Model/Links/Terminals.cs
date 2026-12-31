namespace Nrtk;

internal sealed record TerminalSnapshot(Dictionary<string, long> StationUj, Dictionary<string, RemoteState> Kits);

// The transport owns queues and active spans. Physical terminals only bind those
// spans to the current assembly, or to an explicitly supplied workstation.
internal sealed partial class Terminals
{
    private readonly Dictionary<string, TerminalProfile> profiles = [];
    private readonly Dictionary<string, string> addresses = [];
    private readonly Dictionary<string, BattleUnit> carriers;
    private readonly Dictionary<(string Vehicle, string Part), string> bound = [];
    private readonly Dictionary<string, long> stock = [];
    private readonly HashSet<string> sending = [];
    private readonly Dictionary<string, RemoteState> kits = [];
    private readonly Terrain terrain;
    private readonly Journal journal;
    private readonly Func<BattleUnit, Obstacle[]> others;

    public Terminals(TerminalProfile[] nodes, BattleUnit[] units, Terrain terrain, Journal journal,
        Func<BattleUnit, Obstacle[]> others)
    {
        this.terrain = terrain;
        this.journal = journal;
        this.others = others;
        carriers = units.ToDictionary(u => u.Vehicle);
        foreach (var node in nodes)
        {
            if (node == null || string.IsNullOrWhiteSpace(node.Id) || !profiles.TryAdd(node.Id, node) ||
                node.TransmitWatts <= 0)
                throw new InvalidDataException("Проверьте имена и мощность терминалов.");
            foreach (var address in node.Addresses ?? [])
                if (string.IsNullOrWhiteSpace(address) || !addresses.TryAdd(address, node.Id))
                    throw new InvalidDataException($"Проверьте назначение адреса «{address}».");
            if (node.Station is { } station)
            {
                if (node.Vehicle != "" || node.Part != "" || station.EnergyUj <= 0 ||
                    string.IsNullOrWhiteSpace(station.Side) || !station.Position.Finite() ||
                    !terrain.Contains(new(station.Position.X, station.Position.Y)))
                    throw new InvalidDataException($"Проверьте положение, сторону и питание терминала «{node.Id}».");
                station.Signature.Validate();
                stock.Add(node.Id, station.EnergyUj);
            }
            else if (!carriers.TryGetValue(node.Vehicle, out var unit) || !bound.TryAdd((node.Vehicle, node.Part), node.Id) ||
                unit.Design.Get(node.Part).Profile is not { Kind: PartKind.Controller or PartKind.Radio or PartKind.Module } ||
                unit.Design.Owner(FunctionKind.Radio)?.Id != node.Part &&
                !unit.Build.Design.Connections.Any(c => c.To == node.Part && c.Service == Service.Power))
                throw new InvalidDataException($"Проверьте привязку терминала «{node.Id}» к питаемому устройству.");
        }

        foreach (var (vehicle, u) in carriers)
        {
            if (u.Build.RemoteNodes is not { } kit) continue;
            if (kit.Parts.Any(id => !bound.ContainsKey((vehicle, id))))
                throw new InvalidDataException($"Назначьте терминалы для всех выносных узлов «{vehicle}».");
            kits.Add(vehicle, new(kit.Selected, null));
        }
    }

    public static TerminalProfile[] Defaults(BattleUnit[] units, ActorProfile[] actors)
    {
        var nodes = new List<TerminalProfile>();
        foreach (var u in units)
        {
            var assigned = actors.Where(a => a.Vehicle == u.Vehicle);
            int bytes = u.Build.Radio.QueueBytes;
            string[] local = [u.Vehicle, .. assigned.Where(a => a.Local).Select(a => a.Actor)];
            if (u.Build.RemoteNodes is { } kit)
            {
                nodes.Add(new(u.Vehicle, u.Vehicle, Controller(u), bytes, Addresses: local));
                foreach (string part in kit.Parts)
                    nodes.Add(new($"{u.Vehicle}/{part}", u.Vehicle, part, bytes, Relay: true));
            }
            else if (u.Design.Owner(FunctionKind.Radio) is { } radio)
                nodes.Add(new(u.Vehicle, u.Vehicle, radio.Id, bytes, Addresses: local));
            foreach (var a in assigned.Where(a => !a.Local))
                nodes.Add(new(a.Actor, "", "", bytes, Addresses: [a.Actor],
                    Station: new(u.Position, a.Side, u.Build.Signature)));
        }
        return [.. nodes];
    }

    public TerminalProfile this[string id] => profiles[id];
    public bool Contains(string id) => profiles.ContainsKey(id);
    public string? Resolve(string address) => addresses.GetValueOrDefault(address);

    public RadioEndpoint Endpoint(string id)
    {
        var node = profiles[id];
        if (node.Station is { } station)
            return new(id, station.Side, station.Position, station.Signature, null, "");
        var u = carriers[node.Vehicle];
        return new(id, u.Side, u.World(node.Part), u.Build.Signature, u, node.Part);
    }

    public TerminalState State(string id)
    {
        var node = profiles[id];
        if (node.Station is { } station)
            return station.Available && stock[id] > 0 ? TerminalState.Ready : TerminalState.Offline;
        var u = carriers[node.Vehicle];
        if (u.Payload.Destroyed(node.Part)) return TerminalState.Destroyed;
        var power = u.Allocate();
        if (u.Unavailable(FunctionKind.Controller, power) != null ||
            !u.Equipment.HasSupply(node.Part, power)) return TerminalState.Offline;
        if (u.Build.RemoteNodes?.Parts.Contains(node.Part) == true)
        {
            if (kits[node.Vehicle].Selected != node.Part || !Connected(u, node.Part))
                return TerminalState.Offline;
        }
        else if (u.Design.Owner(FunctionKind.Radio)?.Id == node.Part)
        {
            if (!u.Equipment.Available(FunctionKind.Radio) || !u.Controlled(FunctionKind.Radio, power) ||
                u.Transmitting && !power.Radio) return TerminalState.Offline;
        }
        else if (u.Design.Get(node.Part).Cargo) return TerminalState.Offline;
        if (sending.Contains(id) && u.TerminalWatts.ContainsKey(node.Part) && !power.HasPower(node.Part))
            return TerminalState.Offline;
        return TerminalState.Ready;
    }

    // The local controller bus is implicit only for a built-in radio. Remote
    // modules use actual, separately queued directed links to the controller.
    public double DataRate(string id, bool outgoing, List<DataPort>? ports = null)
    {
        var n = profiles[id];
        return n.Station != null || carriers[n.Vehicle].Design.Owner(FunctionKind.Radio)?.Id != n.Part
            ? double.PositiveInfinity : ControllerRate(n, outgoing, ports);
    }

    public double ControllerRate(TerminalProfile n, bool outgoing, List<DataPort>? ports = null)
    {
        var u = carriers[n.Vehicle];
        if (u.Design.Owner(FunctionKind.Controller) is not { } controller) return 0;
        var power = u.Allocate();
        bool Online(string part) => u.Design.Installed(part) && u.Equipment.HasSupply(part, power);
        return outgoing ? VehicleLink.DataRate(u.Design, controller.Id, n.Part, Online, u.Vehicle, ports)
            : VehicleLink.DataRate(u.Design, n.Part, controller.Id, Online, u.Vehicle, ports);
    }

    internal static bool RequiresWire(PartProfile profile) =>
        profile.Kind == PartKind.Controller || profile.Functions.Contains(FunctionKind.Controller) &&
            !profile.Functions.Contains(FunctionKind.Radio);

    private Dictionary<TransportLink, MountWire> mountWires = [];
    public bool ReleasingWire => mountWires.Values.Any(w => carriers[w.Child].Launch.Action == LaunchAction.Release);

    public void ValidateLinks(TransportLink[] links)
    {
        bool WiredOnly(TerminalProfile node) =>
            node.Station == null && RequiresWire(carriers[node.Vehicle].Design.Get(node.Part).Profile);
        foreach (var link in links)
        {
            if (!profiles.TryGetValue(link.From, out var source) || !profiles.TryGetValue(link.To, out var target))
                throw new InvalidDataException($"Нет терминала для соединения «{link.Id}».");
            if (link.Line == null && (WiredOnly(source) || WiredOnly(target)))
                throw new InvalidDataException($"Для контроллера нужна проводная линия данных «{link.Id}».");
            if (link.Line != null && source.Vehicle == target.Vehicle && WiredRate(link) <= 0)
                throw new InvalidDataException($"Нет линии данных «{link.Line}» для соединения «{link.Id}».");
        }
        mountWires = MountWire.Bind(links, profiles, v => carriers[v].Design, v => carriers[v].Launch.Mount);
    }

    public double WiredRate(TransportLink link, List<DataPort>? ports = null)
    {
        var a = profiles[link.From];
        var b = profiles[link.To];
        if (a.Station != null || b.Station != null || link.Line == null) return 0;
        if (a.Vehicle == b.Vehicle) return WiredRate(carriers[a.Vehicle].Design, a, b, link.Line, ports);
        if (!mountWires.TryGetValue(link, out var wire) ||
            carriers[wire.Child].Launch.Mount is not { } mount ||
            mount.Carrier != (a.Vehicle == wire.Child ? b.Vehicle : a.Vehicle) ||
            mount.Cradle is { } cradle && !carriers[mount.Carrier].CradleReady(cradle) ||
            !carriers[a.Vehicle].Design.Installed(a.Part) || !carriers[b.Vehicle].Design.Installed(b.Part)) return 0;
        ports?.Add(wire.From);
        ports?.Add(wire.To);
        return Math.Min(wire.Rate, Math.Min(DataRate(link.From, true, ports), DataRate(link.To, false, ports)));
    }

    internal static double WiredRate(AssemblyDesign d, TerminalProfile a, TerminalProfile b, string line,
        List<DataPort>? ports = null)
    {
        double rate = 0;
        Connection? selected = null;
        foreach (var c in d.Connections)
        {
            if (c.Service != Service.Data || c.Line != line || c.From != a.Part || c.To != b.Part) continue;
            double limit = Math.Min(d.PortOf(c.From, c.FromPort).BytesPerSecond,
                d.PortOf(c.To, c.ToPort).BytesPerSecond);
            if (limit <= rate) continue;
            selected = c;
            rate = limit;
        }
        if (ports != null && selected != null) DataPort.Add(ports, a.Vehicle, selected);
        return rate;
    }

    // A new reservation cannot silently starve an existing send or operation.
    private static bool Granted(BattleUnit u, PowerPlan plan) =>
        (!u.Transmitting || plan.Radio) && u.TerminalWatts.Keys.All(plan.HasPower);

    private static void Adjust(Dictionary<string, double> loads, string part, int change)
    {
        double watts = loads.GetValueOrDefault(part) + change;
        if (watts == 0) loads.Remove(part);
        else loads[part] = watts;
    }

    public bool Start(string id)
    {
        if (State(id) != TerminalState.Ready || !sending.Add(id)) return false;
        var node = profiles[id];
        if (node.Station != null) return true;
        var u = carriers[node.Vehicle];
        if (u.Design.Owner(FunctionKind.Radio)?.Id == node.Part) u.Transmitting = true;
        else Adjust(u.TerminalWatts, node.Part, node.TransmitWatts);
        if (Granted(u, u.Allocate()) && State(id) == TerminalState.Ready) return true;
        Stop(id);
        return false;
    }

    public void Stop(string id)
    {
        var node = profiles[id];
        if (!sending.Remove(id) || node.Station != null) return;
        var u = carriers[node.Vehicle];
        if (u.Design.Owner(FunctionKind.Radio)?.Id == node.Part) u.Transmitting = false;
        else Adjust(u.TerminalWatts, node.Part, -node.TransmitWatts);
    }

    public long LimitInterval(long elapsedUs)
    {
        foreach (string id in sending)
            if (stock.TryGetValue(id, out long energy))
                elapsedUs = PowerPlan.Until(elapsedUs, energy, profiles[id].TransmitWatts);
        foreach (var (vehicle, state) in kits)
            if (state.Job != null && Working(carriers[vehicle]))
                elapsedUs = Math.Min(elapsedUs, state.Job.RemainingUs);
        return elapsedUs;
    }

    public void Advance(long elapsedUs, long nowUs)
    {
        foreach (string id in sending)
            if (stock.TryGetValue(id, out long energy))
                stock[id] = (long)Math.Max(0, energy - (decimal)elapsedUs * profiles[id].TransmitWatts);
        foreach (var (vehicle, state) in kits)
            if (state.Job != null && Working(carriers[vehicle]))
                AdvanceJob(carriers[vehicle], state, elapsedUs, nowUs);
    }
}
