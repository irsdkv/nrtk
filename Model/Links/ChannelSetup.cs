namespace Nrtk;

public sealed partial record Scenario
{
    // The medium depends on the installed ports. Power, range and outages
    // affect delivery in the episode, not the list of configurable connections.
    public (string? Line, double Limit)[] LinkMedia(TerminalProfile from, TerminalProfile to, Build[] ready)
    {
        string Team(TerminalProfile t) => t.Station?.Side ?? SideOf(t.Vehicle);
        if (from.Id == to.Id || Team(from) != Team(to)) return [];
        AssemblyDesign? Design(TerminalProfile t)
        {
            var v = Vehicles.FirstOrDefault(v => v.Vehicle == t.Vehicle);
            return v == null ? null : ready.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version)?.Design;
        }
        static bool Wireless(TerminalProfile t, AssemblyDesign? d) => t.Station != null ||
            d?.Parts.FirstOrDefault(p => p.Id == t.Part) is { } p && !Nrtk.Terminals.RequiresWire(p.Profile);

        var design = Design(from);
        var options = new List<(string?, double)>();
        if (Wireless(from, design) && Wireless(to, Design(to))) options.Add((null, double.PositiveInfinity));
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
