namespace Nrtk;

public sealed partial record Scenario
{
    private AssemblyDesign? TerminalDesign(string vehicle, Build[] ready)
    {
        var v = Vehicles.FirstOrDefault(v => v.Vehicle == vehicle);
        return v == null ? null : ready.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version)?.Design;
    }

    private LaunchMount? TerminalMount(string vehicle) => Vehicles.FirstOrDefault(v => v.Vehicle == vehicle)?.Mount;

    // The medium depends on the installed ports. Power, range and outages
    // affect delivery in the episode, not the list of configurable connections.
    public (string? Line, double Limit)[] LinkMedia(TerminalProfile from, TerminalProfile to, Build[] ready)
    {
        string Team(TerminalProfile t) => t.Station?.Side ?? SideOf(t.Vehicle);
        if (from.Id == to.Id || Team(from) != Team(to)) return [];
        static bool Wireless(TerminalProfile t, AssemblyDesign? d) => t.Station != null ||
            d?.Parts.FirstOrDefault(p => p.Id == t.Part) is { } p && !Nrtk.Terminals.RequiresWire(p.Profile);

        var design = TerminalDesign(from.Vehicle, ready);
        var options = new List<(string?, double)>();
        if (Wireless(from, design) && Wireless(to, TerminalDesign(to.Vehicle, ready))) options.Add((null, double.PositiveInfinity));
        foreach (var wire in MountWire.Options(from, to, v => TerminalDesign(v, ready), TerminalMount))
            options.Add((wire.Line, wire.Rate));
        if (design != null && from.Vehicle == to.Vehicle)
            foreach (string line in design.Connections.Where(c => c.Service == Service.Data && c.From == from.Part &&
                c.To == to.Part && c.Line != null).Select(c => c.Line!).Distinct())
            {
                double limit = Nrtk.Terminals.WiredRate(design, from, to, line);
                if (limit > 0) options.Add((line, limit));
            }
        return [.. options];
    }

    public Scenario PutLink(TransportLink? current, TransportLink link, Build[] ready)
    {
        if (string.IsNullOrWhiteSpace(link.Id) || Links.Any(l => l != current && l.Id == link.Id))
            throw new InvalidDataException("Укажите свободное имя направления.");
        if (link.Resources.Length == 0) throw new InvalidDataException("Выберите хотя бы один ресурс передачи.");
        if (link.Line != null && Networks.Any(n => n.Link == link.Id))
            throw new InvalidDataException("Перед переходом на провод снимите окно внешней сети.");
        TransportLink[] links = current == null ? [.. Links, link] : [.. Links.Select(l => l == current ? link : l)];
        Transport.Validate(Terminals, links, Resources);
        var from = Terminals.Single(t => t.Id == link.From);
        var to = Terminals.Single(t => t.Id == link.To);
        if (!LinkMedia(from, to, ready).Any(m => m.Line == link.Line))
            throw new InvalidDataException("Нет выбранной линии для этого направления. Проверьте терминалы и провод данных.");
        if (link.Line != null && from.Vehicle != to.Vehicle)
            MountWire.Bind(links, Terminals.ToDictionary(t => t.Id), v => TerminalDesign(v, ready), TerminalMount);
        return this with { Links = links };
    }

    public Scenario RemoveLink(TransportLink link)
    {
        if (Networks.Any(n => n.Link == link.Id) || Outages.Any(o => o.Link == link.Id))
            throw new InvalidDataException("Перед удалением снимите окно внешней сети и перерывы этого направления.");
        return this with { Links = [.. Links.Where(l => l != link)] };
    }

    public Scenario PutResource(TransportResource? current, TransportResource resource)
    {
        if (string.IsNullOrWhiteSpace(resource.Id) || Resources.Any(r => r != current && r.Id == resource.Id))
            throw new InvalidDataException("Укажите свободное имя ресурса для обеих сторон.");
        if (!double.IsFinite(resource.BytesPerSecond) || resource.BytesPerSecond <= 0)
            throw new InvalidDataException("Скорость ресурса должна быть положительной.");
        return this with { Resources = current == null ? [.. Resources, resource] :
            [.. Resources.Select(r => r == current ? resource : r)] };
    }

    public Scenario RemoveResource(TransportResource resource)
    {
        if (Links.FirstOrDefault(l => l.Resources.Contains(resource.Id)) is { } link)
            throw new InvalidDataException($"Сначала уберите ресурс из направления «{link.Id}».");
        return this with { Resources = [.. Resources.Where(r => r != resource)] };
    }
}

// A directional lead occupies physical slots for its lifetime. During a
// transfer the transport also reserves the corresponding bus directions.
internal sealed record MountWire(string Child, DataPort From, DataPort To, double Rate, int FromFree, int ToFree)
{
    public string Line => $"До отделения · {From.Part}/{From.Port} → {To.Part}/{To.Port}";

    internal static IEnumerable<MountWire> Options(TerminalProfile a, TerminalProfile b,
        Func<string, AssemblyDesign?> design, Func<string, LaunchMount?> mount)
    {
        if (a.Station != null || b.Station != null || a.Vehicle == b.Vehicle) yield break;
        string? child = mount(a.Vehicle)?.Carrier == b.Vehicle ? a.Vehicle :
            mount(b.Vehicle)?.Carrier == a.Vehicle ? b.Vehicle : null;
        if (child == null) yield break;

        IEnumerable<(Port Port, int Free)> Ends(TerminalProfile t, PortDirection forbidden)
        {
            if (design(t.Vehicle) is not { } d || d.Parts.FirstOrDefault(p => p.Id == t.Part) is not { } part ||
                !d.Installed(t.Part)) yield break;
            foreach (var p in part.Profile.Ports)
            {
                if (p.Direction == forbidden || !p.Services.Contains(Service.Data) || p.Services.Contains(Service.Mount)) continue;
                int used = d.Connections.Count(c => c.Service == Service.Data &&
                    (c.From == t.Part && c.FromPort == p.Id || c.To == t.Part && c.ToPort == p.Id));
                if (used < p.Slots) yield return (p, p.Slots - used);
            }
        }

        foreach (var (output, available) in Ends(a, PortDirection.In))
            foreach (var (input, free) in Ends(b, PortDirection.Out))
                if (output.Mode == input.Mode)
                    yield return new(child, new(a.Vehicle, a.Part, output.Id, true), new(b.Vehicle, b.Part, input.Id, false),
                        Math.Min(output.BytesPerSecond, input.BytesPerSecond), available, free);
    }

    internal static Dictionary<TransportLink, MountWire> Bind(TransportLink[] links,
        Dictionary<string, TerminalProfile> terminals, Func<string, AssemblyDesign?> design, Func<string, LaunchMount?> mount)
    {
        var result = new Dictionary<TransportLink, MountWire>();
        var used = new Dictionary<(string, string, string), int>();
        foreach (var link in links)
        {
            if (link.Line == null) continue;
            var a = terminals[link.From];
            var b = terminals[link.To];
            if (a.Vehicle == b.Vehicle) continue;
            var choices = Options(a, b, design, mount).Where(w => w.Line == link.Line).ToArray();
            if (choices is not [var wire] || result.ContainsValue(wire))
                throw new InvalidDataException($"Проверьте крепление и свободные разъёмы линии «{link.Id}».");
            Occupy(wire.From, wire.FromFree);
            Occupy(wire.To, wire.ToFree);
            result.Add(link, wire);
        }
        return result;

        void Occupy(DataPort port, int free)
        {
            var key = (port.Vehicle, port.Part, port.Port);
            if ((used[key] = used.GetValueOrDefault(key) + 1) > free)
                throw new InvalidDataException($"Достигнут предел подключений «{port.Vehicle}/{port.Part}/{port.Port}».");
        }
    }
}
