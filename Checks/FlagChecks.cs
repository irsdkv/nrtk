using System.Text.Json.Nodes;

namespace Nrtk;

static class FlagChecks
{
    private sealed class Toggle(Point? approach = null) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply([new() { Command = approach != null && call.Id.Cycle == 1
                ? new(FunctionKind.Drive, approach.Value)
                : new(FunctionKind.Drive, default)
                    { Ground = call.Id.Cycle == 1 || approach != null ? GroundOrder.Off : GroundOrder.Stop }
            }], "Переключить привод"));
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json");
        var first = Scenario.Read<Scenario>(Read("pass.json"));
        var north = first.Vehicles[0] with { Start = new(new(40, 80), 0) };
        var south = first.Vehicles[1];
        var home = first.Goals[0] with { Function = FunctionKind.Drive, Center = new(46, 80), RadiusM = .5 };
        var site = first.Goals[1] with { Function = FunctionKind.Drive, Center = north.Start.Position, RadiusM = 1 };
        var driver = first.Actors[0] with { Local = true, Destination = home.Center, CanUsePayload = false };
        var other = first.Actors[1] with { Charter = "Жди" };
        var plan = first with
        {
            Contest = new(BattleKind.Flag), EndWhen = home.Side, Mode = DecisionMode.Comparison,
            Goals = [home, site], DurationUs = 6_000_000, Vehicles = [north, south], Actors = [driver, other]
        };
        Episode Start(Scenario scenario) => Episode.Load(catalog, Scenario.Write(scenario));
        try
        {
            using var invalid = Start(plan with { Goals = [home, site with { RadiusM = 5.5 }] });
            throw new Exception("A single point cannot count as pickup and delivery.");
        }
        catch (InvalidDataException) { }

        using var liveOnly = Start(plan with
        {
            Actors = [driver with { CanUsePayload = true, Feeds = [new(north.Vehicle, Telemetry: false, Live: true)] }, other]
        });
        liveOnly.Advance(2);
        Check.That(liveOnly.View(driver.Actor) is { Self: null, Streams.Length: 1,
            Objective.Contest: { Progress.Flag: FlagState.Carried, Carrying: false } } &&
            liveOnly.EventsFor(driver.Actor).All(e => e.Input?.Objective?.Contest?.Carrying != true),
            "An observation stream alone never identifies the carrier, even at the initial pickup.");

        using var commander = Start(plan with { Actors = [driver with { Role = ActorRole.Commander }, other] });
        commander.Advance(2);
        Check.That(commander.View(driver.Actor) is { Self.CarryingFlag: false,
            Objective.Contest: { Carrying: false, Progress.Flag: FlagState.Carried } },
            "Primary telemetry for a commander does not reveal private carrier status.");

        using var run = Start(plan);
        run.Advance(2);
        var from = run.ResearchFlag();
        Check.That(from == run.Machines[0].Pose.Position && from!.Value.X > site.Center.X &&
            run.View(driver.Actor).Objective?.Contest is { Carrying: true, Progress.Flag: FlagState.Carried } &&
            run.ResearchSide(home.Side).Objective.Contest is { Carrying: false } &&
            run.View(other.Actor).Objective?.Contest is { Carrying: false, Progress.DroppedAt: null } &&
            run.Events.Count(e => e.Kind == "flag") == 1, "Only the carrier's role knows it carries the moving flag.");
        using var resumed = Episode.Resume(run.Snapshot());
        run.RunToEnd();
        while (!resumed.Finished) resumed.Advance(.017);
        using var done = Episode.Resume(run.Snapshot());
        Check.That(run.EndedEarly && run.Contest?.Flag == FlagState.Delivered && run.Results[0].Achieved &&
            run.ResearchFlag()!.Value.DistanceTo(home.Center) <= home.RadiusM &&
            done.Snapshot() == resumed.Snapshot() && run.Snapshot() == resumed.Snapshot(),
            "Delivery happens at first home entry, including after resume and split frames.");

        using var opponent = Start(plan with { PlayerSide = site.Side });
        opponent.Advance(2);
        try { opponent.ResearchFlag(); throw new Exception("A player received the live carrier position."); }
        catch (InvalidOperationException) { }
        opponent.RunToEnd();
        var result = opponent.ActorResult(other.Actor);
        Check.That(!Scenario.Write(result).Contains(north.Vehicle) && result is
            { Evidence: [], Changes: [], Objective.Contest: { Carrying: false, Progress.Flag: FlagState.Delivered } } &&
            opponent.EventsFor(other.Actor).All(e => e.Kind != "flag"), "The defending role gets the verdict, not the route.");

        var off = driver with { Program = new("toggle", "1", External: true) };
        using var drop = Start(plan with { Actors = [off, other] });
        drop.Bind(off.Actor, new Toggle());
        drop.Advance(1);
        string checkpoint = drop.Snapshot();
        Check.That(drop.Contest is { Flag: FlagState.Dropped, DroppedAt: { } point } && point == site.Center &&
            drop.View(other.Actor).Objective?.Contest?.Progress.DroppedAt == point &&
            drop.View(off.Actor).Objective?.Contest?.Carrying == false, "A loss of function creates a public marker.");
        var forged = JsonNode.Parse(checkpoint)!;
        forged["Flag"]!["Carrier"] = south.Vehicle;
        try { using var invalid = Episode.Resume(forged.ToJsonString()); throw new Exception("Accepted an enemy carrier."); }
        catch (InvalidDataException) { }
        using var resumeDrop = Episode.Resume(checkpoint);
        resumeDrop.Bind(off.Actor, new Toggle());
        resumeDrop.RunToEnd();
        drop.RunToEnd();
        Check.That(drop.Contest is { Flag: FlagState.Carried, DroppedAt: null } && !drop.EndedEarly &&
            !drop.Results[0].Achieved && drop.Events.Count(e => e.Kind == "flag") == 3 &&
            drop.Snapshot() == resumeDrop.Snapshot(), "Recovery is not delivery. The defender wins at timeout.");

        var build = Scenario.Read<Catalog>(catalog).Get("Гранит", 1);
        var wired = build with { Design = build.Design with
        {
            Connections = [.. build.Design.Connections.Select(c =>
                c.To == "drive" && c.Service == Service.Power ? c with { Line = "drive" } : c)]
        } };
        Episode Wired(Scenario scenario) => Episode.Load(Scenario.Write(new Catalog(2, [wired])), Scenario.Write(scenario));
        var close = south with { Start = new(home.Center, Math.PI) };
        var nearby = plan with { Vehicles = [north, close], Goals = [home, site with { RadiusM = 3 }] };
        using var contested = Start(nearby with { Goals = [home with { Center = new(60, 80) },
            site with { Center = new(43, 80), RadiusM = 3 }] });
        Check.That(contested.Contest?.Flag == FlagState.AtBase, "The defender denies simultaneous pickup.");
        using var returned = Wired(nearby with
        {
            Actors = [driver, first.Actors[1] with { Local = true, Destination = site.Center, CanUsePayload = false }]
        });
        returned.CutLine(north.Vehicle, "drive");
        using var dropped = Episode.Resume(returned.Snapshot());
        dropped.RunToEnd();
        Check.That(dropped.Contest?.Flag == FlagState.AtBase && dropped.Events.Count(e => e.Kind == "flag") == 3,
            "A defender touching the dropped token returns it once.");

        var relay = north with { Vehicle = "Смена", Side = home.Side, Start = new(home.Center, 0) };
        var pair = plan with { Vehicles = [north, relay, south],
            Goals = [home with { Vehicles = [north.Vehicle, relay.Vehicle] }, site with { RadiusM = 4 }] };
        var reader = driver with { Actor = "Дубль", Vehicle = relay.Vehicle, Local = false,
            Feeds = [new(north.Vehicle)], Charter = "Жди" };
        using var shared = Start(pair with
        {
            Actors = [driver, other with { Local = true }, reader], Resources = [new("radio", 512)],
            Links = [new("own", relay.Vehicle, reader.Actor, ["radio"], 512, 0),
                new("peer", north.Vehicle, reader.Actor, ["radio"], 512, 0)]
        });
        shared.Advance(2);
        Check.That(shared.View(driver.Actor).Self?.CarryingFlag == true &&
            shared.View(reader.Actor) is { Peers: [{ State: { SampleUs: 1_000_000, CarryingFlag: false } }],
                Objective.Contest.Carrying: false },
            "A second eligible operator receives the peer's telemetry without its private marker.");

        using var tie = Start(pair with { Goals = [
            home with { Center = new(60, 80), Vehicles = [relay.Vehicle, north.Vehicle] },
            site with { Center = new(43, 80), RadiusM = 3 }] });
        Check.That(tie.ResearchFlag() == relay.Start.Position && tie.View(driver.Actor).Objective?.Contest?.Carrying == false,
            "Simultaneous pickup uses the declared candidate order, not the roster or the assigned operator.");
        using var handoff = Wired(pair);
        handoff.Advance(2);
        handoff.CutLine(north.Vehicle, "drive");
        using var atEnd = Episode.Resume(handoff.Snapshot());
        Check.That(atEnd.EndedEarly && atEnd.NowUs == 2_000_000 && atEnd.Contest?.Flag == FlagState.Delivered &&
            atEnd.ResearchFlag() == relay.Start.Position && atEnd.Events.Count(e => e.Kind == "end") == 1,
            "A manual drop in reach of a second eligible machine at home can end the battle immediately.");

        using var deadline = Start(pair with { DurationUs = 2_000_000, Actors = [off, other] });
        deadline.Bind(off.Actor, new Toggle(home.Center));
        deadline.RunToEnd();
        Check.That(!deadline.EndedEarly && deadline.Results[0].Achieved && deadline.ResearchFlag() == relay.Start.Position &&
            deadline.Events.Count(e => e.Kind == "decision") == 4 && deadline.Events.All(e => e.Kind != "discard"),
            "At the scheduled deadline a full final group can complete handoff and delivery.");

        var service = Scenario.Read<Scenario>(Read("service.json"));
        using var supplies = Start(service with
        {
            Contest = plan.Contest, EndWhen = service.Goals[0].Side,
            Goals = [service.Goals[0], service.Goals[1] with { Center = service.Vehicles[0].Start.Position, RadiusM = 4 }]
        });
        for (int i = 0; i < 2; i++)
            Check.That(supplies.ReadStock("Снабженец С", "Склад С", "Мастерская") == null &&
                supplies.Contest?.Flag == FlagState.Carried && supplies.Events.Count(e => e.Kind == "flag") == 1,
                "Re-evaluating unchanged positions after a manual warehouse query cannot duplicate flag transitions.");
    }
}
