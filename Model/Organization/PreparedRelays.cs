namespace Nrtk;

// Connect team radios and their operator workstations. Existing service links stay intact.
// Declared radio paths remain subject to the installed radios, range, power and queues.
// They grant neither subscriptions nor knowledge of the other endpoints' observations.
public static class PreparedRelays
{
    public static Scenario Connect(Scenario basis, Catalog catalog, params string[] vehicles)
    {
        var nodes = basis.Terminals.ToDictionary(n => n.Id);
        var links = basis.Links.ToList();
        var resources = basis.Resources.ToList();
        Build BuildOf(string vehicle)
        {
            var placement = basis.Vehicles.Single(v => v.Vehicle == vehicle);
            return catalog.Get(placement.BuildId, placement.Version);
        }
        string Side(TerminalProfile node) => node.Station?.Side ?? basis.SideOf(node.Vehicle);
        bool Wireless(TerminalProfile node) => node.Station != null
            ? basis.Actors.Any(a => a.Vehicle.Length > 0 && node.Addresses?.Contains(a.Actor) == true)
            : !Terminals.RequiresWire(BuildOf(node.Vehicle).Design.Get(node.Part).Profile);
        RadioProfile Radio(TerminalProfile node) => BuildOf(node.Station == null ? node.Vehicle :
            basis.Actors.First(a => node.Addresses?.Contains(a.Actor) == true).Vehicle).Radio;

        foreach (string vehicle in vehicles.Distinct())
        {
            string side = basis.SideOf(vehicle);
            var relays = nodes.Values.Where(n => n.Vehicle == vehicle && Wireless(n)).ToArray();
            if (relays.Length == 0)
                throw new InvalidDataException($"У машины «{vehicle}» нет радиотерминала для ретрансляции.");
            foreach (var relay in relays)
            {
                nodes[relay.Id] = relay with { Relay = true };
                foreach (var peer in basis.Terminals.Where(n => n.Id != relay.Id && Side(n) == side && Wireless(n)))
                {
                    Add(relay, peer);
                    Add(peer, relay);
                }
            }
        }

        void Add(TerminalProfile from, TerminalProfile to)
        {
            if (links.Any(l => l.From == from.Id && l.To == to.Id && l.Line == null)) return;
            var source = Radio(from);
            var target = Radio(to);
            int rate = Math.Min(source.BytesPerSecond, target.BytesPerSecond);
            string id = $"ретрансляция {links.Count + 1}";
            links.Add(new(id, from.Id, to.Id, [id], rate, Math.Max(source.LatencyUs, target.LatencyUs)));
            resources.Add(new(id, rate));
        }
        return basis with { Terminals = [.. basis.Terminals.Select(n => nodes[n.Id])],
            Links = [.. links], Resources = [.. resources] };
    }
}
