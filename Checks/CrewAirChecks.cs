using System.Text.Json;

namespace Nrtk;

static class CrewAirChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var air = catalog.Builds.First(b => b.Appearance is { Frame: FrameKind.Copter, Kit: KitKind.Scout });
        var ground = catalog.Builds.First(b => b.Origin?.Name == "Пирит");
        const string scout = "Воздушный разведчик", craft = "Коптер";
        var profile = new ActorProfile("Север", scout, craft, new(80, 80), true, false, 15_000_000, false)
        {
            Charter = "Разведывай позицию; Доложи Альфа", CruiseAltitudeM = 12,
            Flight = new(AirMode.Hover, 4, 1, LaunchAction.Vertical)
        };
        var setup = PreparedTeams.Compose(basis with
        {
            DurationUs = 120_000_000, Contest = new(BattleKind.Position, 90), EndWhen = "Север",
            Goals = [new("Север", new(120, 80), 16, FunctionKind.Drive), new("Юг", new(120, 80), 16, FunctionKind.Drive)]
        }, [new(basis.Actors[0] with { Charter = "Жди" }, ground, new(new(20, 55), 0)),
            new(basis.Actors[1] with { Charter = "Жди" }, ground, new(new(135, 80), Math.PI)),
            new(profile, air, new(new(30, 80), 0), ScoresObjective: false)], "Альфа", "Бета");
        string assets = Scenario.Write(catalog.ForScenario(setup));
        using var run = Episode.Load(assets, Scenario.Write(setup));
        run.Advance(45);
        var aircraft = run.Machines.Single(m => m.Vehicle == craft);
        var input = run.View(scout);
        Check.That(input.Objective == null && aircraft is { Flight.Mode: AirMode.Hover, Flight.Landed: false, Z: > 5 } &&
            aircraft.Pose.Position.DistanceTo(new(30, 80)) > 10 && input.Contact != null &&
            run.View("Альфа").Streams.All(s => s.Slice.Source != craft) &&
            run.View("Альфа").Inbox.Any(m => m.Sender == scout && m.Forwarded != null),
            "A non-scoring airborne scout stays aloft at a useful real viewpoint and reports through ordinary mail only.");
        using var resumed = Episode.Resume(run.Snapshot());
        run.Advance(10);
        resumed.Advance(10);
        Check.That(run.Snapshot() == resumed.Snapshot(), "Air-survey route, home and consumption estimate resume exactly.");

        var program = new ReferenceProgram();
        ProgramReply Decide(ActorView view, string memory) => program.DecideAsync(new(default, view, memory), default).Result;
        string remembered = run.Cycle.Memory(scout)!;
        ReferenceProgram.Validate(ProgramSpec.Reference, remembered);
        using var saved = JsonDocument.Parse(remembered);
        var knownHome = saved.RootElement.GetProperty("Position").GetProperty("Survey").GetProperty("Home");
        Point home = new(knownHome.GetProperty("X").GetDouble(), knownHome.GetProperty("Y").GetDouble());
        var current = run.View(scout);
        var dry = current with { NowUs = current.NowUs + 1_000_000,
            Self = current.Self! with { SampleUs = current.NowUs, EnergyUj = 1 }, SelfReceivedUs = current.NowUs };
        var returning = Decide(dry, remembered);
        Check.That(returning.Actions.Any(a => a.Command?.Function == FunctionKind.Drive &&
                a.Command.Target == home) && home.DistanceTo(new(30, 80)) < 1 &&
                returning.Reason.Contains("запас на возвращение"),
            "Measured own energy consumption selects the first known return point before unbounded surveying.");
        var arrived = dry with { Self = dry.Self! with { Pose = new(home, 0), Guidance = home,
            Flight = dry.Self.Flight! with { Speed = 0, Climb = 0 } } };
        Check.That(Decide(arrived, returning.Memory!).Actions.Any(a => a.Command?.Flight?.Climb < 0),
            "The return uses ordinary landing rather than perpetual airborne hold.");
        var searching = Decide(current with { Contact = null, ContactReceivedUs = null, Streams = [] }, remembered);
        Check.That(searching.Actions.Any(a => a.Command?.Flight?.Climb >= 0) && searching.Reason.Contains("соседний обзор"),
            "Losing useful observations selects another local viewpoint without beginning an automatic landing.");
        var ordered = current with { Brief = current.Brief with
            { Directive = new("К точке 60 60", null, TextAuthor.Player, current.NowUs), DirectiveRevision = 1 } };
        var selected = Decide(ordered, remembered);
        Check.That(selected.Actions.Any(a => a.Command?.Target == new Point(60, 60)) &&
            Decide(current with { NowUs = current.NowUs + profile.MaxAgeUs }, remembered).Actions.Length == 0 &&
            Decide(current with { Permissions = [] }, remembered).Actions.All(a => a.Command == null),
            "Explicit routes, data freshness and actual function rights remain authoritative in survey mode.");

        var normal = current with
        {
            Assignment = current.Assignment! with { Destination = current.Self!.Pose.Position },
            Brief = current.Brief with { Charter = current.Brief.Charter with { Text = "" } },
            Self = current.Self! with { Guidance = current.Self.Pose.Position,
                Flight = current.Self.Flight! with { Speed = 0, Climb = 0 } }
        };
        Check.That(Decide(normal, "{}").Actions.Any(a => a.Command?.Flight?.Climb < 0),
            "A normal aircraft without the opt-in charter still requests its ordinary descent at the destination.");
    }
}
