namespace Nrtk;

static class PreparedRelaysChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var field = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        // Short fixture ranges require a real chain inside the existing prepared map.
        // Production loadouts and their ranges remain untouched.
        var scout = field.Builds.Single(b => b.Origin?.Name == "Пирит") with
            { Id = "Проверка · разведчик", Signature = new(RangeM: 180) };
        var relay = field.Builds.Single(b => b.Origin?.Name == "Кремень Связь") with
        {
            Id = "Проверка · ретранслятор", Signature = new(RangeM: 230)
        };
        relay = relay with { Design = relay.Design with
        {
            Connections = [.. relay.Design.Connections.Select(c => c.To == "radio" && c.Service == Service.Power
                ? c with { Line = "питание радио" } : c)]
        } };
        var catalog = new Catalog(2, [scout, relay]);
        PreparedMachine Member(string side, string actor, string vehicle, Build build, Point start, bool local = true,
            string charter = "Без воздействия") =>
            new(new(side, actor, vehicle, start, true, false, 15_000_000, local)
                { Role = local ? ActorRole.Onboard : ActorRole.Operator, Charter = charter }, build, new(start, 0));
        var plan = PreparedTeams.Compose(pass with
        {
            Map = "grove-1", DurationUs = 45_000_000,
            Goals = [new("Север", new(320, 320), 20, FunctionKind.Drive),
                new("Юг", new(320, 320), 20, FunctionKind.Drive)]
        },
        [
            Member("Север", "Штаб", "Пост", scout, new(60, 320), false),
            Member("Север", "Передовой", "Дозор", scout, new(570, 320), charter: "Разведывай позицию; Доложи Штаб"),
            Member("Север", "Первый связист", "Первый узел", relay, new(230, 320)),
            Member("Север", "Второй связист", "Второй узел", relay, new(400, 320)),
            Member("Юг", "Соперник", "Цель", scout, new(620, 320), false)
        ], "Штаб", "Соперник");
        plan = PreparedRotation.Compose(plan, "Резерв связи", "Штаб", "Штаб",
            [new("Второй узел", 0)], 1_000_000, 3_000_000);
        Episode Start(Scenario input) => Episode.Load(Scenario.Write(catalog), Scenario.Write(input));

        using var direct = Start(plan);
        direct.Advance(14);
        Check.That(direct.View("Штаб").Peers.All(p => p.State.Vehicle != "Дозор") &&
            direct.View("Передовой").Contact != null && direct.View("Штаб").Inbox.All(m => m.Forwarded == null),
            "Feeds and address books cannot cross physical range gaps without a configured relay path.");

        var connected = PreparedRelays.Connect(plan, catalog, "Первый узел", "Второй узел");
        using var game = Start(connected);
        game.Advance(3);
        Check.That(game.Machines.All(m => m.Vehicle != "Второй узел") &&
            game.View("Штаб").Peers.All(p => p.State.Vehicle != "Дозор"),
            "A declared relay path cannot use a reserve radio before its real arrival and activation.");
        game.Advance(11);
        var view = game.View("Штаб");
        var sample = view.Peers.Single(p => p.State.Vehicle == "Дозор");
        var report = view.Inbox.First(m => m.Forwarded != null);
        Check.That(sample.ReceivedUs > sample.State.SampleUs && report.Forwarded!.Source == "Дозор" &&
            report.Forwarded.SampleUs < report.ReceivedUs && view.Streams.All(s => s.Slice.Source == "Пост") &&
            view.Contact == null && game.Events.Any(e => e.Kind == "relay"),
            "An admitted powered chain delivers delayed team status and an actual scout report, not a free live observation.");

        game.CutLine("Второй узел", "питание радио");
        game.Advance(16);
        var stale = game.View("Штаб").Peers.Single(p => p.State.Vehicle == "Дозор");
        Check.That(game.NowUs - stale.State.SampleUs >= 15_000_000 &&
            game.View("Передовой").Self!.SampleUs > stale.State.SampleUs,
            "Loss of the relay's actual radio supply interrupts knowledge while the remote scout itself remains active.");
        using var resumed = Episode.Resume(game.Snapshot());
        game.Advance(2);
        resumed.Advance(2);
        Check.That(game.Snapshot() == resumed.Snapshot(), "Relay routing, admission and cut power survive continuation.");
    }
}
