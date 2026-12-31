namespace Nrtk;

static class PreparedRotationChecks
{
    public static void Run()
    {
        const long second = 1_000_000;
        const string lead = "Распорядитель", blue = "Наблюдатель", warehouse = "Резерв красных";
        const string first = "Первая смена", next = "Вторая смена", onboard = "Первый борт";
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var seed = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        Build Pick(string name) => catalog.Builds.Single(b => b.Origin?.Name == name);
        var scout = Pick("Самородок Глаз");
        var gun = Pick("Кварц Башня");
        var gate = new Point(30, 80);
        PreparedMachine Machine(string side, string actor, string vehicle, Build build, Point start, Point target,
            bool local = false, bool payload = false) => new(
                new(side, actor, vehicle, target, true, payload, 8 * second, local)
                    { Role = local ? ActorRole.Onboard : ActorRole.Operator }, build, new(start, 0));
        var team = PreparedTeams.Compose(seed with { DurationUs = 60 * second },
        [
            Machine("Север", lead, "Штабная машина", scout, new(40, 50), new(40, 50)),
            Machine("Юг", blue, "Синяя машина", scout, new(85, 80), new(85, 80)),
            Machine("Север", onboard, first, gun, gate, new(65, 80), true, true),
            Machine("Север", "Второй борт", next, scout, new(30, 100), new(65, 100), true)
        ], lead, blue);
        string host = team.Terminals.Single(t => t.Addresses?.Contains(lead) == true).Id;
        var plan = PreparedRotation.Compose(team, warehouse, lead, host,
            [new(first, 4 * second), new(next, 30 * second)], second, 3 * second);
        Check.That(team.Stock.Length == 0 && team.Boards.Length == 0 &&
            !team.Terminals.Any(t => t.Addresses?.Contains(warehouse) == true) &&
            plan.Stock.All(i => i is { Kind: StockKind.Equipment, Quantity: 1 }) &&
            plan.Actors.SequenceEqual(team.Actors) && plan.Functions.SequenceEqual(team.Functions) &&
            plan.People.SequenceEqual(team.People),
            "Composition must reserve declared finite machines without changing actors, crew or controls in its input.");

        string library = Scenario.Write(catalog.ForScenario(plan));
        using var run = Episode.Load(library, Scenario.Write(plan));
        run.Advance(6);
        Check.That(run.Trips is [{ Stage: TripStage.Transit, DueUs: 8 * second }] &&
            !run.Machines.Any(m => m.Vehicle == first || m.Vehicle == next) &&
            !run.EventsFor(onboard).Any(e => e.Input != null) && run.View(lead).Peers.All(p => p.State.Vehicle != first),
            "Stored onboard programs and vehicles stay absent; departure does not fabricate actor calls or telemetry.");
        using var resumed = Episode.Resume(run.Snapshot());
        foreach (var game in new[] { run, resumed }) game.Advance(16);
        var deployed = run.Machines.Single(m => m.Vehicle == first);
        Check.That(deployed.Pose.Position.DistanceTo(gate) > 5 && deployed.Charges < gun.Assembly.Charges,
            "An admitted reserve must move and expend its real payload load.");
        Check.That(run.Events.Any(e => e.Source == onboard && e.Request?.Function == FunctionKind.Payload &&
                run.Events.Any(result => result.Kind == "accepted" && result.Source == first && result.CommandId == e.CommandId)),
            "A reserve payload request must be admitted through the ordinary control path.");
        Check.That(run.EventsFor(onboard).Any(e => e.Input is { Self.SampleUs: >= 8 * second }) &&
            run.View(lead).Peers.Any(p => p.State.Vehicle == first && p.State.SampleUs >= 8 * second),
            "Reserve action inputs and allied status must come from actual post-arrival samples.");
        Check.That(
            !run.Machines.Any(m => m.Vehicle == next) && run.Inventory.Balances.Single(b => b.Item.Id == next).Free == 1,
            "The later dispatch must still be real free stock while the first reserve participates.");
        Check.That(run.Snapshot() == resumed.Snapshot(), "Transit continuation must preserve the full ordinary battle state.");
        foreach (var game in new[] { run, resumed }) game.Advance(16);
        Check.That(run.Machines.Single(m => m.Vehicle == next).Pose.Position.DistanceTo(new(30, 100)) > 2 &&
            run.Inventory.Balances.All(b => b.Free == 0) && run.Snapshot() == resumed.Snapshot(),
            "A later finite dispatch participates at its own time, with matching state after continuation.");

        // A live ally occupies the declared gate. Only ordinary movement can clear it.
        var blocker = plan.Vehicles.Single(v => v.Vehicle == "Штабная машина");
        var blocked = plan with
        {
            Vehicles = [.. plan.Vehicles.Select(v => v == blocker ? v with { Start = new(gate, 0) } : v)],
            Actors = [.. plan.Actors.Select(a => a.Actor == lead ? a with { Destination = gate } : a)],
            Deliveries = [plan.Deliveries[0], plan.Deliveries[0] with { AtUs = 10 * second },
                plan.Deliveries[0] with { AtUs = 11 * second, Order = plan.Deliveries[0].Order with { Id = "Повторная выдача" } }]
        };
        using var waiting = Episode.Load(library, Scenario.Write(blocked));
        waiting.Advance(12);
        Check.That(waiting.Inventory.Requests is [{ Stage: StockStage.Transit, Reason: "Место прибытия занято" }] &&
            waiting.Inventory.Balances.Single(b => b.Item.Id == first).Free == 0 &&
            !waiting.Machines.Any(m => m.Vehicle == first) && !waiting.EventsFor(onboard).Any(e => e.Input != null),
            "A blocked gate retains one issued asset; duplicate and exhausted requests cannot add another machine.");
        using var blockedSave = Episode.Resume(waiting.Snapshot());
        foreach (var game in new[] { waiting, blockedSave })
        {
            game.SetDirective(lead, new("К точке 45 50"));
            game.Advance(12);
        }
        Check.That(waiting.Inventory.Requests is [{ Stage: StockStage.Ready }] &&
            waiting.Machines.Count(m => m.Vehicle == first) == 1 &&
            waiting.Machines.Single(m => m.Vehicle == first).Pose.Position != gate &&
            waiting.Snapshot() == blockedSave.Snapshot(),
            "Clearing the gate admits the original asset once; a saved blocked trip resumes into normal play.");
    }
}
