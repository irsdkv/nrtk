using System.Text.Json;

namespace Nrtk;

static class TerraMapToolsChecks
{
    public static void Run()
    {
        PreparedGrove();
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name + ".json"));
        using var episode = Episode.Load(Read("catalog"), Read("pass"));
        var view = new ActorView("commander", 0,
            new("own", 1, 0, new(new(200, 1200), 0), 1000000, 0, true, true, false, null), 0, null, null)
        {
            Map = new("basin-1", 0, 100000000),
            TravelProfiles = [new("own", new(5, 2, 10, 1000, 5, 2, 20, .8, .5,
                RoughSpeedFactor: .5, MaxGrade: 2, MaxCrossGrade: 2), null, true)]
        };
        var staged = new List<ActorAction>();
        var context = new TerraToolContext(episode, view.Actor, view, false, staged);
        var module = new TerraMapTools();
        JsonElement Call(string name, string json) => JsonSerializer.SerializeToElement(
            module.Invoke(context, name, JsonSerializer.Deserialize<JsonElement>(json)), TerraToolJson.Options);
        var grid = Call("grid", """{"cell":"A1"}""");
        var map = Call("map", """{"cell":"A1","layers":["surfaces"]}""");
        var route = Call("route", """{"vehicle":"own","to":{"x":300,"y":1200}}""");
        var incomplete = Call("route", """{"vehicle":"own","to":{"x":300}}""");
        var recovered = Call("route", """{"vehicle":"own","to":{"x":300,"y":1200}}""");
        Check.That(grid.GetProperty("ok").GetBoolean() && grid.GetProperty("result").GetProperty("address").GetString() == "A1" &&
            map.GetProperty("result").GetProperty("mapId").GetString() == "basin-1" &&
            map.GetProperty("result").GetProperty("heights").GetArrayLength() == 0 &&
            route.GetProperty("ok").GetBoolean() && !incomplete.GetProperty("ok").GetBoolean() &&
            !incomplete.GetProperty("applied").GetBoolean() && incomplete.GetProperty("error").GetProperty("help").GetString() == "help(route)" &&
            recovered.GetProperty("ok").GetBoolean() && staged.Count == 0 && episode.NowUs == 0,
            "Map tools must read the frozen permitted view rather than the live episode and repair incomplete coordinates without mutation or an origin default.");
        Check.That(!Call("map", """{"layers":["hidden"]}""").GetProperty("ok").GetBoolean() &&
            !Call("route", """{"vehicle":"own","to":{"x":300,"y":1200},"cell":"A1"}""").GetProperty("ok").GetBoolean() &&
            !Call("grid", """{"cell":"A1","point":{"x":1,"y":1}}""").GetProperty("ok").GetBoolean() &&
            !Call("cover", """{"vehicle":"own","threat":{"x":1},"maxSeconds":20}""").GetProperty("ok").GetBoolean() &&
            module.Tools.All(t => t.Description.Contains("Пример:") || t.Name == "grid") &&
            module.Tools.Select(t => t.Name).SequenceEqual(new[] { "map", "grid", "route", "cover" }),
            "Unknown layers, ambiguous destinations and incomplete cover parameters must be repairable; help and the real tools share one catalogue.");
    }

    private static void PreparedGrove()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name + ".json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog")));
        var plan = TerraGame.Prepare(PreparedBattles.Grove(Scenario.Read<Scenario>(Read("pass")), catalog, null), catalog);
        var commander = plan.Actors.Single(a => a.Side == "Север" && a.Role == ActorRole.Commander);
        Check.That(commander.Feeds.Length == 0, "The real preparation check must not restore headquarters direct feeds.");
        using var source = Episode.Load(Scenario.Write(catalog), Scenario.Write(plan));
        using var preparation = new TerraPreparation(source);
        var draft = preparation.Episode;
        var view = draft.View(commander.Actor);
        var staged = new List<ActorAction>();
        var context = new TerraToolContext(draft, commander.Actor, view, true, staged, preparation);
        var tools = new TerraToolCatalog();
        JsonElement Call(TerraToolContext current, string name, object args) => JsonSerializer.SerializeToElement(
            tools.Invoke(current, name, JsonSerializer.SerializeToElement(args, TerraToolJson.Options)), TerraToolJson.Options);
        var start = plan.Vehicles.Single(v => v.Vehicle == "Атлас").Start.Position;
        var announced = view.TravelProfiles.Single(p => p.Vehicle == "Атлас");
        var stored = plan.Stock.Where(s => s.Kind == StockKind.Equipment).Select(s => s.Id).ToHashSet();
        Check.That(view.Self == null && view.Peers.IsEmpty && view.CommandReports.All(r => r.Telemetry == null) &&
            announced.InitiallyDeployed && announced.InitialPosition == start &&
            view.TravelProfiles.Length == plan.Vehicles.Count(v => plan.SideOf(v.Vehicle) == commander.Side) &&
            view.TravelProfiles.Single(p => p.Vehicle == "Базис") is { InitiallyDeployed: false, InitialPosition: null } &&
            view.TravelProfiles.Where(p => stored.Contains(p.Vehicle)).All(p => !p.InitiallyDeployed && p.InitialPosition == null) &&
            view.TravelProfiles.All(p => plan.SideOf(p.Vehicle) == commander.Side),
            "Before the first tick, headquarters sees only its announced deployments and distinguishes stored equipment without live telemetry or enemy positions.");
        var route = Call(context, "route", new { vehicle = "Атлас", to = new { x = 320, y = 320 } });
        var explicitRoute = Call(context, "route", new { vehicle = "Атлас", from = start, to = new { x = 320, y = 320 } });
        var briefing = Call(context, "briefing", new { });
        Check.That(route.GetProperty("ok").GetBoolean() && explicitRoute.GetProperty("ok").GetBoolean() &&
            route.GetProperty("result").GetProperty("startSource").GetString() == "initial-deployment" &&
            route.GetProperty("result").GetProperty("stateEvidence").GetProperty("source").GetString() == "unconfirmed" &&
            route.GetProperty("result").GetProperty("points")[0].GetProperty("x").GetDouble() == start.X &&
            briefing.GetProperty("result").GetProperty("situation").GetProperty("travelProfiles").EnumerateArray()
                .Any(p => p.GetProperty("vehicle").GetString() == "Атлас" && p.GetProperty("initialPosition").ValueKind == JsonValueKind.Object) &&
            staged.Count == 0 && draft.NowUs == 0 && draft.Inventory.Requests.IsEmpty,
            "The registered real Grove route adapter must work before telemetry, expose the same announced starts in briefing and preserve clocks, stock and orders.");
        var reserve = Call(context, "route", new { vehicle = "Базис", to = new { x = 320, y = 320 } });
        var battleContext = new TerraToolContext(draft, commander.Actor, view, false, staged);
        var unknownCurrent = Call(battleContext, "route", new { vehicle = "Атлас", to = new { x = 320, y = 320 } });
        var explicitBattle = Call(battleContext, "route", new { vehicle = "Атлас", from = start, to = new { x = 320, y = 320 } });
        Check.That(!reserve.GetProperty("ok").GetBoolean() && !unknownCurrent.GetProperty("ok").GetBoolean() &&
            unknownCurrent.GetProperty("error").GetProperty("code").GetString() == "position_unavailable" &&
            explicitBattle.GetProperty("ok").GetBoolean() &&
            explicitBattle.GetProperty("result").GetProperty("stateEvidence").GetProperty("source").GetString() == "unconfirmed",
            "A stored reserve never gains a deployed pose, and a battle query never reuses its initial deployment as current telemetry; an explicit point remains a labelled static preview.");

        var sample = new Telemetry("Атлас", 8, 3_000_000, new(new(180, 320), 0), 1, 0, true, true, true, null);
        var report = new CommandReport("Атлас:8", "telemetry", "Атлас", 8, sample.SampleUs,
            [new("Альфа", 3_100_000), new("Лейтенант", 3_500_000), new(commander.Actor, 4_000_000)], sample);
        var reportedView = view with { NowUs = 20_000_000, CommandReports = [report],
            Peers = [new(sample with { Sequence = 7, SampleUs = 1_000_000, Pose = new(start, 0) }, 19_000_000)] };
        var reportedRoute = Call(new(draft, commander.Actor, reportedView, false, staged), "route",
            new { vehicle = "Атлас", to = new { x = 320, y = 320 } });
        var result = reportedRoute.GetProperty("result");
        Check.That(reportedRoute.GetProperty("ok").GetBoolean() && result.GetProperty("points")[0].GetProperty("x").GetDouble() == 180 &&
            result.GetProperty("startSource").GetString() == "command-report" &&
            result.GetProperty("stateEvidence").GetProperty("sampleUs").GetInt64() == 3_000_000 &&
            result.GetProperty("stateEvidence").GetProperty("receivedUs").GetInt64() == 4_000_000 &&
            result.GetProperty("stateEvidence").GetProperty("ageUs").GetInt64() == 17_000_000,
            "Battle routing must use the newest delivered source measurement with original age and final-hop receipt, even when an older peer copy arrived later and the world episode has another position.");
        var retained = sample with { NavigationAvailable = false, NavigationUs = 1_000_000 };
        var navigationView = reportedView with { Peers = [], CommandReports = [report with { Telemetry = retained }] };
        var retainedRoute = Call(new(draft, commander.Actor, navigationView, false, staged), "route",
            new { vehicle = "Атлас", to = new { x = 320, y = 320 } });
        var noPosition = navigationView with { CommandReports = [report with
            { Telemetry = sample with { NavigationAvailable = false, NavigationUs = null, Pose = default } }] };
        Check.That(retainedRoute.GetProperty("ok").GetBoolean() &&
            retainedRoute.GetProperty("result").GetProperty("stateEvidence").GetProperty("positionAgeUs").GetInt64() == 19_000_000 &&
            !Call(new(draft, commander.Actor, noPosition, false, staged), "route", new { vehicle = "Атлас", to = new { x = 320, y = 320 } })
                .GetProperty("ok").GetBoolean(),
            "Loss of navigation must retain the old position's own age, while a first sample without any position cannot create an origin point or fall back to deployment during battle.");

        var lieutenant = commander with { Actor = "Map Lieutenant", Role = ActorRole.Leader, Superior = commander.Actor,
            InitialInfo = "Study the allocated vehicle.", Program = TerraGame.LieutenantSpec };
        var organized = CommandPreparation.Organize(plan, commander.Actor,
            [new(lieutenant, ["Альфа"], ["Атлас"], [])]);
        using var detachment = source.CreateCommandPreparationDraft(organized);
        var local = detachment.View(lieutenant.Actor);
        Check.That(local.TravelProfiles.Select(p => p.Vehicle).SequenceEqual(new[] { "Атлас" }) &&
            local.TravelProfiles[0].InitialPosition == start && local.Feeds.IsEmpty,
            "A lieutenant with no direct feeds sees its allocated initial deployment, without other detachment or opponent starts.");
    }
}
