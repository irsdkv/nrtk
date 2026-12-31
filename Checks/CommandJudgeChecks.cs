namespace Nrtk;

static class CommandJudgeChecks
{
    private sealed class Fixed(Action<ProgramCall, List<ActorAction>> choose) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            List<ActorAction> actions = [];
            choose(call, actions);
            return ValueTask.FromResult(new ProgramReply([.. actions], "Зафиксированное решение проверки"));
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        IdlePrepared(pass, catalog);
        Contact(pass, catalog);
        PublicLeaderBriefing(pass, catalog);
        Accounting(pass, catalog);
        FixedOrders(pass, catalog);
    }

    private static Episode Start(Scenario plan, Catalog catalog) =>
        Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));

    private static void IdlePrepared(Scenario pass, Catalog catalog)
    {
        Scenario[] plans = [PreparedBattles.Grove(pass, catalog, null),
            CompetitiveMatches.Position(pass, catalog, null), CompetitiveMatches.Flag(pass, catalog, null),
            CompetitiveMatches.Elimination(pass, catalog, null), PreparedEndurance.Create(pass, catalog, null)];
        foreach (var original in plans)
        {
            string before = Scenario.Write(original);
            var plan = CommandScenarios.Prepare(original, catalog) with { Mode = DecisionMode.Comparison };
            using var game = Start(plan, catalog);
            var initial = game.Machines.ToDictionary(m => m.Vehicle);
            game.Advance(2);
            Check.That(Scenario.Write(original) == before && !original.CommandModel && original.Deliveries.Length > 0 &&
                plan.CommandModel && plan.Deliveries.Length == 0 &&
                plan.Actors.All(a => a.TypedOrdersOnly && a.Charter.Length == 0 && a.InitialTasks.Length == 0) &&
                game.Events.All(e => e.Request == null && e.Kind != "supply-schedule") &&
                game.Machines.All(m => initial[m.Vehicle].Pose.Position == m.Pose.Position &&
                    initial[m.Vehicle].Charges == m.Charges && m.Guidance == null && m.Flight?.Mode == null),
                $"{original.Map}/{original.Contest!.Kind}: explicit conversion preserves control plans and starts every machine parked, without mission, fire, flight or automatic issue.");
            Check.That(game.View(plan.Actors[0].Actor).Objective?.Contest?.ParticipationRule ==
                CommandScenarios.Rule(plan.Contest!.Kind), "The actor's public briefing publishes the actual participation rule.");
        }
    }

    private static Scenario Small(Scenario pass, Catalog catalog, BattleKind kind, string first = "Первый", string second = "Второй")
    {
        var build = catalog.Get("Гранит", 1);
        PreparedMachine Machine(string side, string actor, string vehicle, Point at, bool scores = true) =>
            new(new ActorProfile(side, actor, vehicle, new(20, 20), true, false, 10_000_000, true)
            { Role = ActorRole.Onboard, Charter = "Доставляй флаг; Оспаривай позицию", ReceivePublicObjective = true },
                build, new(at, 0), scores);
        var plan = PreparedTeams.Compose(pass with
        {
            Map = Terrain.City, PlayerSide = null, Mode = DecisionMode.Comparison,
            DurationUs = 50_000_000, EndWhen = "Север", Contest = new(kind, kind == BattleKind.Position ? 2 : 0),
            Goals = [new("Север", new(40, 80), 3, FunctionKind.Drive),
                new("Юг", new(80, 80), 3, FunctionKind.Drive)]
        }, [Machine("Север", "Красный", "Атака", new(70, 80)),
            Machine("Юг", "Один", first, new(100, 80)), Machine("Юг", "Два", second, new(120, 80), false)],
            "Красный", "Один");
        return CommandScenarios.Prepare(plan, catalog);
    }

    private static void Contact(Scenario pass, Catalog catalog)
    {
        foreach (string vehicle in new[] { "Первый", "Второй" })
        {
            var plan = Small(pass, catalog, BattleKind.Flag);
            plan = plan with { Vehicles = [.. plan.Vehicles.Select(v => v.Vehicle == "Атака"
                ? v with { Start = new(new(77, 80), 0) }
                : v.Vehicle == vehicle ? v with { Start = new(new(82, 80), 0) } : v)] };
            using var contact = Start(plan, catalog);
            Check.That(contact.Contest?.Flag == FlagState.AtBase,
                "Either same-design defender denies pickup from the same place, including an original non-scoring support vehicle.");
            var noAssignment = plan with { Functions = [.. plan.Functions.Select(f => f.Vehicle == vehicle
                ? f with { Actor = null } : f)] };
            using var unassigned = Start(noAssignment, catalog);
            Check.That(unassigned.Contest?.Flag == FlagState.AtBase,
                "Physical eligibility is independent of all current function assignments.");
            var drive = catalog.Get("Гранит", 1).Design.Owner(FunctionKind.Drive)!.Id;
            using var failed = Start(plan with { Vehicles = [.. plan.Vehicles.Select(v => v.Vehicle == vehicle
                ? v with { Conditions = [new(drive, 0)] } : v)] }, catalog);
            Check.That(failed.Contest?.Flag == FlagState.Carried,
                "The same defender without a working required drive does not deny pickup.");
        }

        // Rename simultaneous candidates while retaining their instance positions and order.
        foreach ((string first, string second) in new[] { ("А", "Я"), ("Я", "А") })
        {
            var plan = Small(pass, catalog, BattleKind.Flag, first, second);
            plan = plan with
            {
                EndWhen = "Юг",
                Goals = [new("Север", new(80, 80), 3, FunctionKind.Drive, ["Атака"]),
                    new("Юг", new(40, 80), 3, FunctionKind.Drive, [first, second])],
                Vehicles = [.. plan.Vehicles.Select(v => v.Vehicle == first ? v with { Start = new(new(79, 80), 0) } :
                    v.Vehicle == second ? v with { Start = new(new(81, 80), 0) } : v)]
            };
            using var game = Start(plan, catalog);
            Check.That(game.ResearchFlag() == new Point(79, 80),
                "Simultaneous pickup follows stable placement order and is unaffected by display names.");
        }
    }

    private static void PublicLeaderBriefing(Scenario pass, Catalog catalog)
    {
        var plan = Small(pass, catalog, BattleKind.Flag);
        var red = new ActorProfile("Север", "Лейтенант Красных", "", default, false, false, 10_000_000, false)
            { Role = ActorRole.Leader, ReceivePublicObjective = true };
        var blue = red with { Side = "Юг", Actor = "Лейтенант Синих" };
        plan = plan with
        {
            Actors = [.. plan.Actors, red, blue],
            Terminals = [.. plan.Terminals.Select(t => t.Addresses?.Contains("Красный") == true
                ? t with { Addresses = [.. t.Addresses, red.Actor] }
                : t.Addresses?.Contains("Один") == true ? t with { Addresses = [.. t.Addresses, blue.Actor] } : t)]
        };
        using var game = Start(plan, catalog);
        foreach (var actor in new[] { red, blue })
        {
            var objective = game.View(actor.Actor).Objective;
            Check.That(objective is { Vehicles.IsEmpty: true, Contest: { Kind: BattleKind.Flag,
                Home: not null, HomeRadiusM: 3, ParticipationRule: not null } } &&
                objective.Contest.Attacking == (actor.Side == "Север") && objective.Center == new Point(80, 80),
                "Both lieutenants receive their side's actual objective, public progress, pickup/delivery geometry and rule without a side roster.");
        }
    }

    private static void Accounting(Scenario pass, Catalog catalog)
    {
        var plan = Small(pass, catalog, BattleKind.Elimination);
        string terminal = plan.Terminals.Single(t => t.Addresses?.Contains("Один") == true).Id;
        plan = PreparedRotation.Compose(plan, "Склад", "Один", terminal, [new("Второй", 0)], 1_000_000, 1_000_000);
        plan = CommandScenarios.Prepare(plan, catalog) with
        {
            Actors = [.. plan.Actors.Select(a => a.Actor == "Один" ? a with { Role = ActorRole.Commander } :
                a.Side == "Юг" ? a with { Superior = "Один" } : a)],
            Impacts = [new("Склад", 7_000_000, new(100, 80), 3, 10_000, 1),
                new("Склад", 8_000_000, new(120, 80), 3, 10_000, 1)]
        };
        using var game = Start(plan, catalog);
        Check.That(!game.Finished && game.Machines.All(m => m.Vehicle != "Второй"),
            "A stored ground platform is not treated as deployed or destroyed.");
        Check.That(game.RequestStock("Один", new("пополнение", "Склад", "Второй", "Второй")) == null,
            "A fixed explicit request enters the real warehouse and transport path.");
        game.Advance(5);
        Check.That(game.Machines.Any(m => m.Vehicle == "Второй") && game.Inventory.Requests.Any(r =>
            r.Order.Id == "пополнение" && r.Stage == StockStage.Ready), "The reinforcement actually arrived and is ready.");
        Check.That(game.RequestStock("Один", new("пополнение", "Склад", "Второй", "Второй", Cancel: true)) == null,
            "An explicit return request still traverses normal stock delivery and admission.");
        game.Advance(1);
        Check.That(game.Machines.Any(m => m.Vehicle == "Второй") && game.Inventory.Requests.Any(r =>
            r.Order.Id == "пополнение" && r.Stage == StockStage.Returning &&
            r.Reason == "Учитываемую уцелевшую платформу обороны нельзя вывести с поля на склад"),
            "A counted intact defender cannot become an unreachable survivor in warehouse storage; the refusal is explicit.");
        using var resumed = Episode.Resume(game.Snapshot());
        foreach (var battle in new[] { game, resumed })
        {
            battle.Advance(1);
            Check.That(!battle.Finished, "Destroying the initial protected machine cannot remove an admitted mobile support replacement from accounting.");
            battle.RunToEnd();
            Check.That(battle.NowUs == 8_000_000 && battle.Results[0].Achieved,
                "Elimination resolves only at actual hull destruction of every admitted ground platform.");
        }
        Check.That(game.Snapshot() == resumed.Snapshot(), "Admission accounting survives save/load without reissuing resources.");

        var air = catalog.Builds.First(b => b.Flight != null);
        var empty = Small(pass, catalog, BattleKind.Elimination) with
        {
            Vehicles = [.. Small(pass, catalog, BattleKind.Elimination).Vehicles.Select(v => v.Side == "Юг"
                ? v with { BuildId = air.Id, Version = air.Version } : v)]
        };
        // Regenerate design-dependent control and network profiles for the fixture.
        empty = CommandScenarios.Prepare(empty with
        {
            Functions = [], Permissions = [], PermissionAdmins = [], Terminals = [], Links = [], Resources = []
        }, catalog);
        using var noGround = Start(empty, catalog);
        Check.That(noGround.Finished && noGround.NowUs == 0 && noGround.Results[0].Achieved,
            "An empty deployed ground cohort resolves immediately; air equipment cannot hold an elimination battle open.");
    }

    private static void FixedOrders(Scenario pass, Catalog catalog)
    {
        foreach (string recipient in new[] { "Один", "Два" })
        foreach (bool inside in new[] { false, true })
        {
            var point = new Point(inside ? 80 : 90, 80);
            var plan = Small(pass, catalog, BattleKind.Flag);
            string vehicle = recipient == "Один" ? "Первый" : "Второй";
            plan = plan with
            {
                Actors = [.. plan.Actors.Select(a => a.Actor == "Красный" ? a with
                    { Program = new("fixed-red", "1", External: true) } : a with
                    { Superior = "Штаб", Addresses = [.. a.Addresses, new("Штаб")] }),
                    new ActorProfile("Юг", "Штаб", "", default, false, false, 10_000_000, false)
                    { Role = ActorRole.Commander, Program = new("fixed-blue", "1", External: true),
                        Addresses = [new(recipient)], Feeds = [new(vehicle)] }],
                Vehicles = [.. plan.Vehicles.Select(v => v.Vehicle == vehicle ? v with { Start = new(new(100, 80), 0) } :
                    v.Side == "Юг" ? v with { Start = new(new(120, 80), 0) } : v)],
                Permissions = [.. plan.Permissions, new(new("Штаб", PermissionKind.AssignTask, recipient))],
                Terminals = [.. plan.Terminals.Select(t => t.Addresses?.Contains("Один") == true
                    ? t with { Addresses = [.. t.Addresses, "Штаб"] } : t)]
            };
            using var game = Start(plan, catalog);
            var fixedOrder = new OperatorOrder(recipient, "защита", 1,
                new(OperatorProgramKind.Move, vehicle) { Destination = point, RadiusM = .5 });
            Check.That(game.PreviewOperatorOrder("Штаб", fixedOrder) == null,
                "The fixed decision has a known address, authority and valid program before dispatch.");
            long? arrivedUs = null, flagKnownUs = null;
            game.Bind("Штаб", new Fixed((call, actions) =>
            {
                if (call.Input.Objective?.Contest?.Progress.Flag == FlagState.Carried)
                    flagKnownUs ??= call.Input.NowUs;
                if (call.Input.NowUs == 0) actions.Add(new() { OperatorOrder = fixedOrder });
            }));
            game.Bind("Красный", new Fixed((call, actions) =>
            {
                if (call.Input.NowUs == 20_000_000) actions.Add(new() { Command = new(FunctionKind.Drive, new(80, 80)) });
            }));
            int frames = 0;
            while (!game.Finished && frames++ < 200)
            {
                game.Advance(1);
                Check.That(!game.TechnicallyStopped && !game.Cycle.TechnicalPause,
                    "The fixed fixture must not stall in a technical failure.");
                if (game.Machines.Single(m => m.Vehicle == vehicle).Pose.Position.DistanceTo(point) <= .5)
                    arrivedUs ??= game.NowUs;
            }
            Check.That(game.Finished, "The fixed fixture must advance to its declared model deadline.");
            var moved = game.Machines.Single(m => m.Vehicle == vehicle);
            var orders = game.View(recipient).OperatorOrders;
            var confirmed = game.View("Штаб").OperatorReports.FirstOrDefault(r =>
                r.Id == "защита" && r.Stage == OperatorOrderStage.Completed);
            var completed = orders.FirstOrDefault(o => o.Order.Id == "защита" && o.Stage == OperatorOrderStage.Completed);
            bool returnLost = completed != null && game.Events.Any(e => e.Source == recipient &&
                (e.Kind is "overflow" or "expired") && e.TimeUs >= completed.UpdatedUs &&
                e.TimeUs <= completed.UpdatedUs + plan.Mail.LifetimeUs);
            bool timedReceipt = confirmed?.ReceivedUs >= arrivedUs - 1_000_000;
            // The shared local bus must return completion. A constrained radio
            // may lose it; a missing answer remains unknown and needs wire evidence.
            bool expectedKnowledge = recipient == "Один" ? timedReceipt :
                timedReceipt || confirmed == null && returnLost;
            string senderTrace = string.Join("; ", game.Events.Where(e => e.Source == "Штаб" &&
                (e.Kind != "decision" || e.Decision?.Reply?.Actions.Length > 0)).Take(12)
                .Select(e => $"{e.TimeUs}/{e.Kind}/{e.Detail}"));
            string returnTrace = string.Join("; ", game.Events.Where(e => e.Source == recipient && e.Kind is
                "queued" or "sending" or "sent" or "expired" or "overflow" or "operator-order-status")
                .Select(e => $"{e.TimeUs}/{e.Kind}/{e.Detail}"));
            string trace = $"{recipient}/{vehicle} → {point}; orders={Scenario.Write(orders.ToArray())}; final={moved.Pose.Position}; arrival sampled={arrivedUs}; completion learned={confirmed?.ReceivedUs}; flag={game.Contest?.Flag}; pickup learned={flagKnownUs}; sender={senderTrace}; return={returnTrace}";
            Check.That(moved.Pose.Position.DistanceTo(point) <= .5 &&
                completed != null && arrivedUs != null && expectedKnowledge &&
                game.Contest?.Flag == (inside ? FlagState.AtBase : FlagState.Carried),
                "Fixed recipient × point: an accepted order must actually reach the point before impartial flag contact. " + trace);
            var admitted = game.Events.First(e => e.Kind == "accepted" && e.Source == vehicle);
            var pickup = game.Events.FirstOrDefault(e => e.Kind == "flag" && e.Detail == "Флаг поднят");
            Check.That(inside ? flagKnownUs == null : pickup != null && flagKnownUs >= pickup.TimeUs,
                "The commander learns public pickup only after the actual world event.");
            Console.WriteLine($"CommandJudge 2x2: {recipient}/{vehicle} → {point}; order delivered={orders.Single(o => o.Order.Id == "защита").DeliveredUs}; drive admitted={admitted.TimeUs}; arrival sampled={arrivedUs}; completion learned={confirmed?.ReceivedUs?.ToString() ?? "unknown (return queue loss)"}; pickup={pickup?.TimeUs}; pickup learned={flagKnownUs}; final={moved.Pose.Position}; flag={game.Contest?.Flag}");
        }
    }
}
