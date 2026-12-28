namespace Nrtk;

public sealed partial record Scenario
{
    public Scenario PutTerminal(TerminalProfile? previous, TerminalProfile node, bool? vehicleAddress = null)
    {
        if (string.IsNullOrWhiteSpace(node.Id) || Terminals.Any(t => t != previous && t.Id == node.Id))
            throw new InvalidDataException("Укажите свободное имя терминала для обеих сторон.");
        if (node.QueueBytes <= 0 || node.TransmitWatts <= 0)
            throw new InvalidDataException("Размер очереди и мощность передачи должны быть положительными.");
        if (node.Station is { } station)
        {
            if (station.EnergyUj <= 0 || !station.Position.Finite() ||
                !new Terrain(Map).Contains(new(station.Position.X, station.Position.Y)))
                throw new InvalidDataException("Укажите точку станции в пределах карты и положительный запас энергии.");
            station.Signature.Validate();
        }
        TerminalProfile[] nodes = previous == null ? [.. Terminals, node] :
            [.. Terminals.Select(t => t == previous ? node : t)];
        if (vehicleAddress is bool connect)
        {
            // Onboard actors use their machine's own endpoint. A remote station,
            // board or unrelated device must not be rebound along with it.
            string[] local = [node.Vehicle, .. Actors.Where(a => a.Local && a.Vehicle == node.Vehicle).Select(a => a.Actor)];
            nodes = nodes.Select(t =>
            {
                if (t == node && connect) return t with { Addresses = [.. (t.Addresses ?? []).Union(local)] };
                if ((connect || t == node) && t.Addresses?.Any(local.Contains) == true)
                    return t with { Addresses = [.. t.Addresses.Except(local)] };
                return t;
            }).ToArray();
        }
        return this with { Terminals = nodes };
    }

    public Scenario RemoveTerminal(TerminalProfile node)
    {
        if (Links.FirstOrDefault(l => l.From == node.Id || l.To == node.Id) is { } link)
            throw new InvalidDataException($"Сначала измените или удалите направление «{link.Id}».");
        if (Boards.Any(b => node.Addresses?.Contains(b.Address) == true))
            throw new InvalidDataException("Перенесите сервис на другой терминал в «Связь и данные → Общая картина».");
        if (Terminals.Length == 1)
            throw new InvalidDataException("Сначала создайте другую станцию или терминал. Без терминалов включится автоматическая сеть.");
        return this with { Terminals = [.. Terminals.Where(t => t != node)] };
    }
}
