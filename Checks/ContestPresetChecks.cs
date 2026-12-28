namespace Nrtk;

static class ContestPresetChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var supplied = Scenario.Read<Catalog>(Read("catalog.json"));
        var personal = supplied.Builds[0] with { Id = "Парк · Флюорит" };
        var catalog = FieldCatalog.Extend(supplied, new(2, [personal]));

        Episode Start(string? player, BattleKind kind = BattleKind.Position)
        {
            var plan = ContestPresets.Create(pass, catalog, kind, player).ExplicitControl();
            Check.That(plan.Vehicles[0].BuildId != personal.Id && pass.Contest == null &&
                pass.Vehicles[0].BuildId == "Гранит", "Use the bundled version even after a collision, leaving classic intact.");
            return Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        }

        using var baseline = Start(null);
        baseline.RunToEnd();
        Check.That(baseline.Results is [{ Achieved: true }, { Achieved: false }] &&
            baseline.EndedEarly && baseline.NowUs > 25_000_000 && baseline.Contest?.HeldUs == 15_000_000,
            "The reference pair plays through the approach and a full capture with time for a player decision.");

        using var defense = Start("Юг");
        defense.Advance(10);
        defense.SetDirective("Бета", new("К точке 82 80"));
        defense.RunToEnd();
        Check.That(defense.Results is [{ Side: "Юг", Achieved: true }] && !defense.EndedEarly &&
            defense.Events.Count(e => e.Kind == "position") >= 2 && defense.Contest?.HeldUs == 0,
            "A defender redirect in the same encounter interrupts the capture and holds until the deadline.");

        using var attack = Start("Север");
        attack.Advance(10);
        attack.SetDirective("Альфа", new("Без воздействия"));
        attack.RunToEnd();
        Check.That(attack.Results is [{ Side: "Север", Achieved: false }] && !attack.EndedEarly,
            "Without action by the attacker the defender can deny control.");

        using var target = Start(null, BattleKind.Elimination);
        target.RunToEnd();
        var platform = target.Inspect("Вега");
        Check.That(target.EndedEarly && target.NowUs > 20_000_000 && target.Results[0].Achieved &&
            platform.Damage.Parts[platform.Design.Root.Id].Durability == 0,
            "The elimination encounter allows time for a decision and reaches actual platform destruction.");

        var hits = target.Events.Where(e => e.Kind == "effect.hit" && e.Source == "Атлас").ToArray();
        var drive = platform.Design.Owner(FunctionKind.Drive)!;
        var driveLoss = hits.Single(e => e.Detail.Contains($"· {drive.Id} · прочность") &&
            e.Detail.Contains("узел выведен из строя"));
        var payload = platform.Design.Owner(FunctionKind.Payload)!;
        var payloadLoss = hits.Single(e => e.Detail.Contains($"· {payload.Id} · прочность") &&
            e.Detail.Contains("узел выведен из строя"));
        var loss = hits.Single(e => e.TimeUs == target.NowUs &&
            e.Detail.Contains($"Вега · Основа «{platform.Design.Root.Profile.Name}» · {platform.Design.Root.Id} · прочность"));
        using var restored = Episode.Resume(target.Snapshot());
        var selected = restored.ResearchResults().Highlights.Where(h => h.Kind == "effect.hit" && h.Source == "Атлас");
        Check.That(selected.Select(h => h.Order).SequenceEqual([hits[0].Order, driveLoss.Order, payloadLoss.Order, loss.Order, hits[^1].Order]) &&
            restored.ResearchPayloadLosses("Вега").Single(h => h.Slot == payload.Id).Hit.Order == payloadLoss.Order &&
            restored.Events[driveLoss.Order - 1] == driveLoss && restored.Events[loss.Order - 1] == loss,
            "Keep the drive, payload and platform losses between the first and last hit, including after reload.");

        using var survive = Start("Юг", BattleKind.Elimination);
        survive.Advance(10);
        survive.SetDirective("Бета", new("К точке 78 80"));
        survive.RunToEnd();
        var survivor = survive.Inspect("Вега");
        Check.That(survive.Results is [{ Side: "Юг", Achieved: true }] && !survive.EndedEarly &&
            !survive.Machines.Single(m => m.Vehicle == "Вега").Drive &&
            survivor.Damage.Parts[survivor.Design.Root.Id].Durability > 0,
            "Changing the route can preserve the platform even if the drive fails.");

        Endurance(pass, catalog);
        Flag(pass, catalog);
        FlagDelivery(pass, catalog);
    }

    private static void Endurance(Scenario pass, Catalog catalog)
    {
        Scenario Prepare(Build[]? roster = null) =>
            ContestPresets.Create(pass, catalog, BattleKind.Endurance, "Юг", roster).ExplicitControl();
        Episode Start(Scenario plan) => Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        var options = ContestPresets.DefenseOptions(catalog);
        Build Pick(string name) => options.Single(b => b.Origin!.Name == name);
        var heavy = Pick("Оникс Двойка");
        var pair = Prepare();
        var defense = Prices.Quote(pair, catalog, "Юг");
        var attack = Prices.Quote(pair, catalog, "Север");
        Check.That(defense.Affordable && defense.Limit == 550 && attack.Total > 3 * defense.Limit &&
            !Prices.Quote(Prepare([heavy, heavy]), catalog, "Юг").Affordable,
            "The default pair fits the budget. Replacing a defender does not raise the cap.");

        using var game = Start(pair);
        var point = pair.Goals.Single(g => g.Side == "Юг");
        foreach (var (at, count) in new[] { (70, 3), (125, 6), (165, 9) })
        {
            game.Advance(at - game.NowUs / 1e6);
            Check.That(!game.Finished && game.Machines.Count(m => m.Side == "Север" &&
                m.Pose.Position.DistanceTo(point.Center) <= point.RadiusM) == count,
                "Three groups actually reach the position at distinct times in the default episode.");
        }
        game.RunToEnd();
        Check.That(game.PlayerScore is { Destroyed: > 0, Lost: > 0 },
            "Both sides expend real equipment. Enemy losses are scored separately from time held.");

        using var solo = Start(Prepare([heavy]));
        solo.RunToEnd();
        Check.That(solo.EndedEarly && solo.NowUs < game.NowUs,
            "A single defender holds for less time than the default pair in this episode.");

        var light = Pick("Флюорит");
        var trio = Prepare([light, light, Pick("Самородок Глаз")]);
        using var group = Start(trio);
        group.RunToEnd();
        Check.That(group.Results is [{ Side: "Юг", Achieved: true }] &&
            group.PlayerScore!.Destroyed < game.PlayerScore!.Destroyed &&
            trio.Actors.Count(a => a.Side == "Юг" && a.CanDrive) == 3,
            "Three affordable vehicles can hold to the deadline while inflicting less damage.");
    }

    private static void FlagDelivery(Scenario pass, Catalog catalog)
    {
        var plan = ContestPresets.Create(pass, catalog, BattleKind.Flag, "Север");
        var first = plan.Vehicles[0];
        var home = plan.Goals[0];
        var second = first with { Vehicle = "Смена", Side = home.Side, Start = new(new(8, 97), 0) };
        var pair = plan with { Vehicles = [.. plan.Vehicles, second],
            Goals = [home with { Vehicles = [first.Vehicle, second.Vehicle] }, plan.Goals[1]] };
        Episode Start(long? cut = null) =>
            Episode.Load(Scenario.Write(catalog.ForScenario(pair)), Scenario.Write(pair), cut);

        using var blind = Start(44_000_000);
        blind.Advance(47);
        Check.That(blind.View("Альфа") is { Self: { SampleUs: 43_000_000, CarryingFlag: false },
            Objective.Contest: { Progress.Flag: FlagState.Carried, Carrying: false } },
            "A pickup after the link cut is public but the assigned vehicle is not identified.");
        blind.RunToEnd();
        Check.That(!blind.Results[0].Achieved && blind.EventsFor("Альфа").All(e =>
            e.Input?.Objective?.Contest?.Carrying != true && e.Request?.Target != home.Center),
            "No private cue or automatic return from an unseen pickup.");

        using var connected = Start();
        connected.Advance(47);
        Check.That(connected.View("Альфа") is { Self: { SampleUs: 46_000_000, CarryingFlag: false },
            Objective.Contest: { Progress.Flag: FlagState.Carried, Carrying: false } },
            "A positive sample in flight cannot change the actor's input.");
        using var revoked = Episode.Resume(connected.Snapshot());
        revoked.SetFeed("Альфа", new(first.Vehicle, false, true));
        revoked.Advance(1);
        Check.That(revoked.View("Альфа") is { Self.SampleUs: 46_000_000, Objective.Contest.Carrying: false },
            "Revoking telemetry in flight blocks the private cue.");
        using var resumed = Episode.Resume(connected.Snapshot());
        resumed.Advance(1);
        Check.That(resumed.View("Альфа") is { Self: { SampleUs: 47_000_000, CarryingFlag: true },
            SelfReceivedUs: > 47_000_000, Objective.Contest.Carrying: true },
            "The positive sample becomes available on delivery after resume.");
        resumed.RunToEnd();
        connected.RunToEnd();
        Check.That(connected.Results[0].Achieved && connected.Snapshot() == resumed.Snapshot() &&
            connected.EventsFor("Альфа").First(e => e.Input?.Objective?.Contest?.Carrying == true)
                .Input is { NowUs: 48_000_000, Self.CarryingFlag: true },
            "Only the next decision uses delivered evidence and sends the operator home.");

        using var stale = Start(49_000_000);
        stale.Advance(49);
        Check.That(stale.View("Альфа").Objective?.Contest?.Carrying == true, "The operator received the pickup.");
        stale.Advance(2);
        Check.That(stale.View("Альфа") is { Self: { SampleUs: 48_000_000, CarryingFlag: true },
            Objective.Contest: { Progress.Flag: FlagState.Carried, Carrying: false } },
            "At the age limit a dated receipt remains available without a current cue.");
        stale.RunToEnd();
        Check.That(stale.Results[0].Achieved && stale.EventsFor("Альфа").All(e =>
            e.Input is not { NowUs: >= 51_000_000, Objective.Contest.Carrying: true }),
            "An accepted return continues without supplying new decisions with an expired cue.");
    }

    private static void Flag(Scenario pass, Catalog catalog)
    {
        var plan = ContestPresets.Create(pass, catalog, BattleKind.Flag, null).ExplicitControl();
        var fleet = catalog.ForScenario(plan);
        Episode Start(Scenario s) => Episode.Load(Scenario.Write(fleet), Scenario.Write(s));

        using var relay = Start(plan);
        relay.Advance(60);
        Check.That(relay.View("Альфа").Objective?.Contest?.Carrying == true &&
            relay.View("Бета").Objective?.Contest is { Carrying: false, Progress.DroppedAt: null } &&
            relay.Machines[0].Guidance == plan.Goals[0].Center,
            "Only the carrier receives the return cue. Its operator sends an actual route home.");
        relay.RunToEnd();
        Check.That(relay.EndedEarly && relay.Contest?.Flag == FlagState.Delivered && relay.Results[0].Achieved,
            "The reference operator completes both legs.");

        using var guard = Start(plan with { PlayerSide = "Юг" });
        guard.Advance(10);
        guard.SetDirective("Бета", new("К точке 103 103"));
        guard.RunToEnd();
        Check.That(guard.Results is [{ Achieved: true }] && guard.Contest?.Flag == FlagState.AtBase,
            "Redirecting the defender can deny pickup in the same encounter.");

        using var overrideRoute = Start(plan with { PlayerSide = "Север" });
        overrideRoute.Advance(10);
        overrideRoute.SetDirective("Альфа", new("К точке 99 97"));
        overrideRoute.Advance(60);
        using var cleared = Episode.Resume(overrideRoute.Snapshot());
        overrideRoute.RunToEnd();
        cleared.SetDirective("Альфа", null);
        cleared.RunToEnd();
        Check.That(overrideRoute.Contest?.Flag == FlagState.Carried && !overrideRoute.Results[0].Achieved &&
            cleared.Contest?.Flag == FlagState.Delivered && cleared.Results[0].Achieved,
            "A player route persists after pickup. Clearing it restores automatic return after resume.");

        // Isolate a loss on the return leg with both payloads idle and a cuttable drive line.
        var build = fleet.Builds[0];
        fleet.Builds[0] = build with { Design = build.Design with
        {
            Connections = [.. build.Design.Connections.Select(c =>
                c.To == "drive" && c.Service == Service.Power ? c with { Line = "drive" } : c)]
        } };
        var defender = plan.Actors[1] with { Destination = new(130, 103), Charter = "Без воздействия" };
        using var recovery = Start(plan with { Actors = [plan.Actors[0] with { Charter = "Без воздействия" }, defender] });
        recovery.Advance(48);
        recovery.CutLine("Атлас", "drive");
        var marker = recovery.View("Бета").Objective?.Contest?.Progress.DroppedAt;
        recovery.RunToEnd();
        Check.That(marker != null && recovery.EventsFor("Бета").Any(e => e.Request?.Target == marker) &&
            recovery.Contest?.Flag == FlagState.AtBase && recovery.Machines[1].Pose.Position.DistanceTo(defender.Destination) < 1,
            "The defender reacts to the public drop, returns the flag and resumes its assigned route.");
    }
}
