namespace Nrtk;

public sealed record EquipmentResult(string Vehicle, string Side, bool Present, bool Ready, bool Destroyed,
    int InitialCharges, int Charges, decimal InitialEnergyUj, decimal InitialFuelMl,
    IReadOnlyList<SourceState> Sources, PayloadState Damage, Dictionary<FunctionKind, string> Problems,
    MechanicalState Mechanics, Assignments Control, Point? Target);

public sealed record SideResult(string Side, int OnMapLosses, long OnMapWorkUs, long OffMapWorkUs,
    int Destroyed, int ChargesUsed, decimal InitialEnergyUj, decimal RemainingEnergyUj,
    decimal FuelUsedMl, decimal RemainingFuelMl, long StationUsedUj, long StationRemainingUj,
    int DeliveriesPending, int JobsWaiting, int JobsWorking);

public sealed record PendingMessage(string Side, string Stage, long Id, string Sender,
    string[] Recipients, long DeadlineUs, long? DueUs);

public readonly record struct CandidateResult(string Side, string Vehicle, bool Present, bool InArea, string? Problem)
{
    public bool Achieved => Present && InArea && Problem == null;
}

public sealed record NodeJob(string Vehicle, long CommandId, string Part, bool Deploy, long RemainingUs);

public sealed record ResearchResult(SideResult[] Sides, EquipmentResult[] Equipment,
    Dictionary<string, int> Consumed, PendingMessage[] Messages, PendingEffect[] Effects, Highlight[] Highlights,
    Dictionary<string, int> Actions, Dictionary<string, int> Missed, CandidateResult[] Candidates, NodeJob[] NodeJobs);

public sealed partial record Catalog
{
    // Match the same exact build, version and part as a physical exchange.
    public Dictionary<string, PowerProfile> SpareSources()
    {
        var sources = new Dictionary<string, PowerProfile>();
        foreach (var build in Builds)
        foreach (var part in build.Design.Parts)
            if (part.Profile.Kind is PartKind.Battery or PartKind.Generator)
                sources.Add(WorkOrder.Model(build, part.Id),
                    part.Profile.Power ?? PowerProfile.Standard(part.Profile.Kind, build.Assembly));
        return sources;
    }
}

public sealed partial class Episode
{
    // Use the original version and overrides, including damage and partial
    // charges at t=0. No second battle is run to reconstruct opening balances.
    private static EquipmentResult EquipmentAtEnd(BattleUnit u, Placement start)
    {
        decimal energy = 0, fuel = 0;
        foreach (var part in u.Build.Design.Parts)
        {
            if (part.Profile.Kind is not (PartKind.Battery or PartKind.Generator)) continue;
            var profile = part.Profile.Power ?? PowerProfile.Standard(part.Profile.Kind, u.Build.Assembly);
            var state = start.Conditions.FirstOrDefault(c => c.Part == part.Id);
            energy += state?.EnergyUj ?? profile.CapacityUj;
            fuel += state?.FuelMl ?? profile.FuelMl;
        }
        var power = u.Allocate();
        Dictionary<FunctionKind, string> problems = [];
        foreach (var f in Enum.GetValues<FunctionKind>())
            if ((u.Design.Owner(f) != null || f == FunctionKind.Radio && u.Build.RemoteNodes != null) &&
                u.Unavailable(f, power) is { } reason) problems[f] = reason;
        return new(u.Vehicle, u.Side, u.Present, u.Ready, u.Payload.Destroyed(u.Design.Root.Id),
            u.InitialCharges, u.Equipment.Charges, energy, fuel,
            u.Equipment.Sources, u.Payload.Capture(), problems, u.Mechanics.Capture(), u.Control, u.Target);
    }

    private PendingMessage[] PendingMessages()
    {
        var state = transport.Capture();
        List<PendingMessage> rows = [];
        string Side(string sender) => actors.GetValueOrDefault(sender)?.Side ??
            machines.GetValueOrDefault(sender)?.Side ?? Scenario.Boards.FirstOrDefault(b => b.Address == sender)?.Side ??
            nodes.FirstOrDefault(n => n.Id == sender)?.Station?.Side ?? "";
        void Add(Transport.Batch b, string stage, long? due = null) =>
            rows.Add(new(Side(b.Message.Sender), stage, b.Message.Id, b.Message.Sender,
                [.. b.Copies.Select(c => c.Target.Address)], b.Message.DeadlineUs, due));
        foreach (var b in state.Waiting) Add(b, "В очереди");
        foreach (var a in state.Sending) Add(a.Batch, "Передача");
        foreach (var f in state.Sent) Add(f.Batch, "В пути", f.DueUs);
        foreach (var p in delivery.PendingAcks)
            rows.Add(new(Side(p.Message.Sender), "Ожидание подтверждения", p.Message.Id, p.Message.Sender,
                [.. p.RetryAt.Keys], p.Message.DeadlineUs, null));
        return [.. rows];
    }

    public ResearchResult ResearchResults()
    {
        if (PlayerSide != null) throw new InvalidOperationException("Полные итоги доступны исследователю.");
        var equipment = roster.Zip(Scenario.Vehicles, EquipmentAtEnd).ToArray();
        var inventory = Inventory;
        var people = People;
        var network = terminals.Capture();
        var stations = network.StationUj;
        List<NodeJob> nodeJobs = [];
        foreach (var (vehicle, kit) in network.Kits)
            if (kit.Job is { } job)
                nodeJobs.Add(new(vehicle, job.CommandId, job.Order.Part, job.Order.Deploy, job.RemainingUs));
        var jobs = Jobs;
        var consumed = inventory.Requests.GroupBy(r => r.Order.Item)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.Order.Quantity - r.Remaining));

        var spareSources = Installed().SpareSources();

        SideResult Totals(string side)
        {
            var staff = people.Where(p => p.Side == side).ToArray();
            var machines = equipment.Where(e => e.Side == side).ToArray();
            var sources = machines.SelectMany(m => m.Sources).ToArray();
            var local = nodes.Where(n => n.Station?.Side == side).ToArray();
            var warehouses = Scenario.Boards.Where(b => b.Side == side).Select(b => b.Address).ToHashSet();
            var sites = Scenario.WorkSites.Where(s => s.Side == side).Select(s => s.Id).ToHashSet();
            decimal initial = machines.Sum(m => m.InitialEnergyUj), remaining = sources.Sum(s => s.EnergyUj);
            decimal initialFuel = machines.Sum(m => m.InitialFuelMl), fuel = sources.Sum(s => s.FuelMl);
            // The slot holds the outbound spare or the removed part, including in transit.
            foreach (var item in Scenario.Stock)
            {
                if (item.Spare is not { } before || !warehouses.Contains(item.Warehouse)) continue;
                var after = stock.Item(item.Id).Spare!;
                var profile = spareSources.GetValueOrDefault(before.Model);
                if (profile is { JoulesPerMl: > 0 })
                {
                    decimal perMl = profile.JoulesPerMl * 1_000_000m;
                    initialFuel += before.EnergyUj / perMl;
                    fuel += after.EnergyUj / perMl;
                }
                else if (profile?.CapacityUj > 0 || item.Kind == StockKind.Battery)
                {
                    initial += before.EnergyUj;
                    remaining += after.EnergyUj;
                }
            }
            // Warehouse withdrawals first replenish the receiver. Only the
            // difference from the final device balance was actually spent.
            int Loaded(StockKind kind) => Scenario.Stock.Where(i => warehouses.Contains(i.Warehouse) && i.Kind == kind)
                .Sum(i => consumed.GetValueOrDefault(i.Id));
            return new(side, staff.Count(p => p.LostUs != null), staff.Sum(p => p.OnMapWorkUs),
                staff.Sum(p => p.OffMapWorkUs), machines.Count(m => m.Destroyed),
                machines.Sum(m => m.InitialCharges - m.Charges) + Loaded(StockKind.Light), initial, remaining,
                initialFuel + Loaded(StockKind.Fuel) - fuel, fuel,
                local.Sum(n => n.Station!.EnergyUj - stations[n.Id]), local.Sum(n => stations[n.Id]),
                inventory.Requests.Count(r => warehouses.Contains(r.Order.Warehouse) && r.Stage is
                    StockStage.Reserved or StockStage.Preparing or StockStage.Transit or StockStage.Arrived or StockStage.Returning),
                jobs.Count(j => sites.Contains(j.Order.Site) && j.Stage == WorkStage.Waiting),
                jobs.Count(j => sites.Contains(j.Order.Site) && j.Stage == WorkStage.Working));
        }
        return new([.. Scenario.Goals.Select(g => Totals(g.Side))], equipment, consumed, PendingMessages(), [.. PendingDeliveries()],
            journal.Index.Highlights(), new(journal.Index.Actions), new(journal.Index.Missed),
            Finished && Scenario.Contest == null ? [.. Scenario.Goals.SelectMany(Candidates)] : [], [.. nodeJobs]);
    }
}
