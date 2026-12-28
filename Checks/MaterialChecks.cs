using System.Text.Json.Nodes;

namespace Nrtk;

static class MaterialChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var target = Scenario.Read<Catalog>(Read("catalog.json")).Builds[0];
        var source = target with
        {
            Id = "Носитель", Effect = new(new("Тест", 500_000, 5_000_000, 1),
                new("Метка", 100, 1), new(1, 0))
        };
        var actor = scenario.Actors[0] with { Local = true, CanDrive = false, FieldTarget = new(44, 80, .85) };
        var other = scenario.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false };
        string vehicle = actor.Vehicle, victim = other.Vehicle;
        var setup = scenario with
        {
            Actors = [actor, other], DurationUs = 9_000_000, CommandLifetimeUs = 500_000,
            Vehicles = [new(vehicle, source.Id, 1, new(new(40, 80), Math.PI)),
                new(victim, target.Id, 1, new(new(44, 80), 0))],
            Budget = new(actor.Side, 300)
        };
        Episode Start(Scenario plan, Build? origin = null) =>
            Episode.Load(Scenario.Write(new Catalog(2, [origin ?? source, target])), Scenario.Write(plan));

        const string board = "Склад", spare = "Запас", site = "Пост", part = "payload";
        var service = setup with
        {
            People = [new("Мастер", other.Side, false, true, 0, 0)],
            WorkSites = [new(site, other.Side, 1)],
            Terminals = [new(vehicle, vehicle, "radio", 4096, Addresses: [vehicle, actor.Actor]),
                new(victim, victim, "radio", 4096, Addresses: [victim, other.Actor, board])],
            Boards = [new(other.Side, board, [], [])],
            Permissions = [new(new(other.Actor, PermissionKind.IssueStock, board, Scope: "запас"))],
            Stock = [new(spare, board, "запас", StockKind.Consumable)],
            WorkOrders = [new("Ремонт", site, victim, part, WorkKind.Repair, 1_000_000, spare)],
            SupplyRoutes = [new(board, victim, true, 1, 1_000_000, 1_000_000)],
            Deliveries = [new(1_000_000, other.Actor, new("1", board, spare, victim))]
        };
        using var run = Start(service);
        run.Advance(5);
        var original = Prices.Quote(target, setup.Vehicles[1]).Lines.Single(l => l.Serial == Spare.OriginalSerial(victim, part));
        long module = original.Amount;
        Check.That(run.PlayerScore == null && run.ResearchLosses().Length == 0 && run.Jobs.Single().Stage == WorkStage.Completed &&
            run.PartState(victim, part).Durability == 12, "The first loss has already been repaired at the checkpoint.");
        var saved = run.Snapshot();
        using var resume = Episode.Resume(saved);
        run.RunToEnd();
        resume.RunToEnd();
        Check.That(run.Events.Count(e => e.Kind == "effect.hit") == 2 && run.PartState(victim, part).Durability == 0 &&
            run.PlayerScore == new MaterialScore(actor.Side, module, 0) && run.Results.Count(r => r.Material != null) == 1 &&
            run.Snapshot() == resume.Snapshot() && resume.PlayerScore == run.PlayerScore,
            "Two damaging hits separated by repair, save and reload disable one physical serial.");
        Check.That(run.ResearchLosses().SequenceEqual(resume.ResearchLosses()) &&
            run.ResearchLosses().Single() == (other.Side, original),
            "The finished research breakdown keeps the original purchase line across repair and reload.");
        using var restart = resume.Restart();
        restart.RunToEnd();
        Check.That(restart.PlayerScore == run.PlayerScore, "A restart recomputes the result from a fresh roster.");

        var exchange = service with
        {
            Stock = [new(spare, board, "запас", StockKind.Module, Spare: new("Смена", WorkOrder.Model(target, part), 12))],
            WorkOrders = [service.WorkOrders[0] with { Kind = WorkKind.Replace }]
        };
        using var swap = Start(exchange);
        swap.Advance(5);
        using var swapped = Episode.Resume(swap.Snapshot());
        swapped.RunToEnd();
        Check.That(swapped.PartState(victim, part) is { Serial: "Смена", Durability: 0 } &&
            swapped.PlayerScore == new MaterialScore(actor.Side, 2 * module, 0),
            "The replacement carries a new serial. Both it and the returned damaged part count exactly once.");
        var parts = swapped.ResearchLosses();
        Check.That(parts.Length == 2 && parts.Contains((other.Side, original)) &&
            parts.Contains((other.Side, original with { Item = spare, Serial = "Смена" })),
            "The replacement is listed under the original warehouse item, separate from the vehicle.");

        using var external = Start(service with { Impacts = [new(board, 0, new(44, 80), .2, 100, 1)] });
        external.Advance(5);
        using var repaired = Episode.Resume(external.Snapshot());
        repaired.RunToEnd();
        Check.That(external.Jobs.Single().Stage == WorkStage.Completed && repaired.PartState(victim, part).Durability == 0 &&
            repaired.PlayerScore == new MaterialScore(actor.Side, 0, 0) && repaired.ResearchLosses().Length == 0,
            "A scripted effect retires the serial without credit even if it later receives a hostile hit.");
        using var preexisting = Start(service with
        {
            Vehicles = [setup.Vehicles[0], setup.Vehicles[1] with { Conditions = [new(part, 0)] }]
        });
        preexisting.RunToEnd();
        Check.That(preexisting.PlayerScore?.Destroyed == 0, "A part disabled before entry cannot earn credit.");

        // A single hostile delivery reaches all parts, including the loose generator.
        // No machine surcharge, fuel, charges or carrier expenditure is a material kill.
        var carrier = source with
        {
            Assembly = source.Assembly with { Charges = 1 },
            Effect = source.Effect with
            {
                Delivery = source.Effect.Delivery with { Mode = DeliveryMode.SingleUse, ReachM = 5 },
                Impact = new(1, 0, 3)
            }
        };
        var player = setup with { PlayerSide = actor.Side };
        using var battle = Start(player, carrier);
        battle.Advance(3);
        Check.That(battle.PlayerScore == null && battle.Results.Count == 0 &&
            battle.PartState(victim, target.Design.Root.Id).Durability == 0, "Players see no live material score.");
        using var loaded = Episode.Resume(battle.Snapshot());
        loaded.RunToEnd();
        using var done = Episode.Resume(loaded.Snapshot());
        long equipment = Prices.Quote(target).Lines.Where(l => l.Serial != null).Sum(l => l.Amount);
        Check.That(done.PlayerScore == new MaterialScore(actor.Side, equipment, 0) &&
            done.ResearchLosses().Length == 0 && done.Results.Single().Material == done.PlayerScore &&
            done.ActorResult(actor.Actor).Outcome.Material == null,
            "Only the finished scoreboard reports the aggregate, never an actor's view.");
        using var output = new MemoryStream();
        done.WriteReport(output);
        var result = JsonNode.Parse(output.ToArray())!["Results"]![0]!["Material"]!.AsObject();
        Check.That(result.Count == 3 && result["Side"]!.GetValue<string>() == actor.Side &&
            result["Destroyed"]!.GetValue<long>() == equipment && result["Lost"]!.GetValue<long>() == 0,
            "A player export discloses totals only, without identities or health.");
        using var opposite = Start(player with { Budget = new(other.Side, 300) }, carrier);
        opposite.RunToEnd();
        Check.That(opposite.PlayerScore == new MaterialScore(other.Side, 0, equipment),
            "An alternate view cannot switch the reference side or score an opponent's spent carrier.");
        using var self = Start(setup with { Actors = [actor with { FieldTarget = new(40, 80, .85) }, other] });
        self.RunToEnd();
        Check.That(self.PartState(vehicle, part).Durability == 0 && self.PlayerScore == new MaterialScore(actor.Side, 0, 0),
            "Friendly damage earns nothing.");
        using var temporary = Start(setup, source with { Effect = source.Effect with { Impact = new(0, 2_000_000) } });
        temporary.RunToEnd();
        Check.That(temporary.PlayerScore == new MaterialScore(actor.Side, 0, 0), "Outages do not score.");
        using var classic = Start(setup with { Budget = null });
        classic.RunToEnd();
        Check.That(classic.PlayerScore == null && JsonNode.Parse(classic.Snapshot())!["Losses"] == null,
            "Classic episodes have no score or loss ledger.");

        var invalid = JsonNode.Parse(saved)!;
        var rows = invalid["Losses"]!.AsArray();
        rows.Add(rows[0]!.DeepClone());
        Reject();
        rows.RemoveAt(1);
        rows[0]!["CommandId"] = -1;
        Reject();
        invalid["Losses"] = null;
        Reject();

        void Reject()
        {
            try
            {
                using var broken = Episode.Resume(invalid.ToJsonString());
                throw new Exception("A corrupt or missing record reset the score.");
            }
            catch (InvalidDataException) { }
        }
    }
}
