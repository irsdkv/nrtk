using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nrtk;

static class EpisodeChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json"), scenario = Read("pass.json");
        var battle = Episode.Load(catalog, scenario);
        var first = battle.Scenario.Actors[0];
        var timer = Stopwatch.StartNew();
        battle.RunToEnd();
        timer.Stop();
        var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        int bytes = JsonSerializer.SerializeToUtf8Bytes(battle.Events, options).Length;
        Console.WriteLine($"Model {battle.NowUs / 1e6}s: {timer.Elapsed.TotalMilliseconds:F2} ms, " +
            $"{battle.Events.Count} events, {bytes} bytes of UTF-8 JSON");

        foreach (var actor in battle.Scenario.Actors)
        {
            var decisions = battle.EventsFor(actor.Actor).Where(e => e.Kind == "decision").ToArray();
            Check.That(decisions.Length == 60 && decisions[^1].TimeUs == battle.NowUs &&
                decisions[0].Input!.Self == null && decisions[1].Request?.Function == FunctionKind.Drive &&
                decisions.All(d => d.TimeUs == d.Input!.NowUs + battle.Scenario.IntervalUs),
                "Apply every complete cycle, including the last, from its frozen inputs.");
            Check.That(decisions.Any(d => d.Request?.Function == FunctionKind.Payload &&
                    d.Request.Target == d.Input!.Contact?.Estimate) &&
                battle.Events.Any(e => e.Source == actor.Vehicle && e.Kind == "effect.hit") &&
                battle.Machines.Single(m => m.Vehicle == actor.Vehicle).Pose.Position == actor.Destination,
                "Both sides must move, decide from personal estimates and deliver effects.");
        }

        var failure = battle.Events.First(e => e.Kind == "refused" && e.Source == first.Vehicle &&
            e.Detail.Contains("недоступна"));
        Check.That(battle.Events.Any(e => e.Kind == "effect.hit" && e.TimeUs < failure.TimeUs &&
                e.Detail.Contains(first.Vehicle)) &&
            battle.EventsFor(first.Actor).Any(e => e.TimeUs > failure.TimeUs &&
                e.Input?.Self is { Payload: false, Charges: > 0 } && e.Request == null),
            "Component loss must affect a later admission and a subsequent informed decision.");

        var framed = Episode.Load(catalog, scenario);
        framed.Advance(1, stopForSave: true);
        Check.That(framed.CanSave && framed.NowUs == 0, "Saving at startup cannot open a cycle.");
        framed.Advance(2.2);
        var frozen = framed.Machines;
        int count = framed.Events.Count;
        long pausedAt = framed.NowUs;
        framed.Paused = true;
        framed.Advance(5, stopForSave: true);
        Check.That(!framed.CanSave && framed.Paused && pausedAt is > 2_000_000 and < 3_000_000 && framed.NowUs == pausedAt &&
            framed.Events.Count == count && frozen.SequenceEqual(framed.Machines),
            "Pause between decisions must freeze motion, energy and messages.");
        try
        {
            framed.Snapshot();
            throw new Exception("Saving an unfinished decision must be rejected.");
        }
        catch (InvalidOperationException) { }
        framed.Paused = false;
        framed.Speed = 4;
        framed.Advance(5, stopForSave: true);
        Check.That(framed.CanSave && framed.NowUs == 3_000_000 &&
            framed.Events.Count(e => e.Kind == "decision") == 6,
            "Stop after both results at the next boundary, before starting any new call.");
        framed = Episode.Resume(framed.Snapshot());
        framed.Speed = 4;
        for (int i = 0; i < 600 && !framed.Finished; i++)
        {
            framed.Advance((i % 3 + 1) / 60.0);
            _ = framed.View(first.Actor);
        }
        Check.That(framed.Finished && framed.Events.SequenceEqual(battle.Events) &&
            framed.Results.SequenceEqual(battle.Results) && framed.Machines.SequenceEqual(battle.Machines),
            "Variable frames, speed and view reads must not change the event sequence or state.");

        CheckYieldedFrames(catalog, scenario, battle);

        var pending = Episode.Load(catalog, scenario);
        pending.Advance(18);
        string snapshot = pending.Snapshot();
        Check.That(JsonNode.Parse(snapshot)!["Effects"]!.AsArray().Count > 0,
            "Exercise a pending impact and the recovery timer.");
        var continued = Episode.Resume(snapshot);
        continued.RunToEnd();
        Check.That(continued.Snapshot() == battle.Snapshot(),
            "Continuation must not reapply a decision, reroll an earlier estimate or drop a pending effect.");

        var cut = Episode.Load(catalog, scenario, 2_100_000);
        cut.Advance(2);
        var before = cut.View(first.Actor);
        var firstCommand = cut.Events.Single(e => e.Source == first.Actor && e.Kind == "decision" &&
            e.TimeUs == 2_000_000).Request!.Id;
        var alternative = Episode.Resume(cut.Snapshot());
        cut.RunToEnd();
        alternative.RunToEnd();
        Check.That(cut.Snapshot() == alternative.Snapshot(),
            "An outstanding message and the future return cut must survive a save.");
        var after = cut.View(first.Actor);
        Check.That(before.Self != null && after == before with { NowUs = cut.NowUs } &&
            cut.Machines[0].Pose.Position == first.Destination && !cut.Machines[0].Payload &&
            cut.Events.Any(e => e.Kind == "accepted" && e.Source == first.Vehicle &&
                e.CommandId == firstCommand && e.TimeUs == 2_625_000) &&
            cut.Events.Any(e => e.Kind == "sample" && e.Source == first.Vehicle && e.Detail.Contains("отметка есть")),
            "The forward order must arrive and the sensor still detect without refreshing remote knowledge.");
        var visible = cut.EventsFor(first.Actor);
        Check.That(visible.Where(e => e.CommandId == Message.Number(firstCommand)).Select(e => (e.Kind, e.TimeUs)).SequenceEqual(
            [("decision", 2_000_000L), ("queued", 2_000_000L), ("sending", 2_000_000L), ("sent", 2_125_000L)]),
            "The operator sees when its first command finishes sending even after losing the return channel.");
        Check.That(visible.Where(e => e.TimeUs >= 2_100_000)
            .All(e => e.Source == first.Actor && (e.Kind is "decision" or "queued" or "sending" or "sent")
                && e.Input?.Contact == null && (e.Input == null || e.Input.Self == before.Self)),
            "The actor log cannot disclose a cut, remote arrival, damage or later measurements.");

        var reassigned = Episode.Load(catalog, scenario);
        reassigned.Advance(2);
        reassigned.SetControl(first.Vehicle, FunctionKind.Drive, false);
        reassigned.SetControl(first.Vehicle, FunctionKind.Drive, true);
        reassigned = Episode.Resume(reassigned.Snapshot());
        reassigned.Advance(4);
        Check.That(reassigned.Events.Any(e => e.Source == first.Vehicle && e.Kind == "refused" &&
                e.TimeUs == 2_625_000 && e.Detail.Contains("Назначение")) &&
            reassigned.Events.Any(e => e.Source == first.Vehicle && e.Kind == "accepted" && e.TimeUs == 5_625_000),
            "Returning control to the same actor must not revalidate an earlier order in transit.");

        CheckPower(JsonNode.Parse(catalog)!, JsonNode.Parse(scenario)!);
        CheckRoutes(Scenario.Read<Catalog>(catalog).Builds[0], Scenario.Read<Scenario>(scenario));
        CheckStandby(Scenario.Read<Catalog>(catalog).Builds[0], Scenario.Read<Scenario>(scenario));
        var input = JsonNode.Parse(scenario)!;
        input["DurationUs"] = 25_500_000;
        input["Goals"]![1]!["Function"] = "Drive";
        var partial = Episode.Load(catalog, input.ToJsonString());
        partial.RunToEnd();
        Check.That(Episode.Resume(partial.Snapshot()).Snapshot() == partial.Snapshot() &&
            partial.CanSave && partial.NowUs == 25_500_000 && partial.Events.Count(e => e.Kind == "decision") == 50 &&
            partial.Results.Count(r => r.Achieved) == 1,
            "A fractional tail advances the world without extra decisions. Goals are independent.");
        var broken = JsonNode.Parse(partial.Snapshot())!;
        broken["Results"]![0] = null;
        try
        {
            Episode.Resume(broken.ToJsonString());
            throw new InvalidOperationException("A finished save must contain the result for each side.");
        }
        catch (InvalidDataException) { }
        input["DurationUs"] = 1_000_000;
        input["Actors"]![0]!["Local"] = true;
        var local = Episode.Load(catalog, input.ToJsonString());
        local.RunToEnd();
        Check.That(local.Events.Any(e => e.Kind == "accepted" && e.TimeUs == 1_000_000) &&
            !local.Events.Any(e => e.Source == first.Actor && e.Kind == "queued"),
            "The last full local decision takes effect at the boundary without radio transport.");

        input["Vehicles"]![0]!["Start"]!.AsObject().Remove("Heading");
        try
        {
            Episode.Load(catalog, input.ToJsonString());
            throw new InvalidOperationException("A missing heading cannot silently default to zero.");
        }
        catch (JsonException) { }
    }

    private static void CheckYieldedFrames(string catalog, string scenario, Episode baseline)
    {
        using var run = Episode.Load(catalog, scenario);
        int yields = 0;
        bool Yield() { yields++; return true; }
        run.Advance(.04, yieldAfterStep: Yield);
        Check.That(run.NowUs == 0 && yields == 0, "A short frame cannot split a model step to meet its work limit.");
        run.Advance(.06, yieldAfterStep: Yield);
        Check.That(run.NowUs == 100_000 && yields == 1, "Fractional frame time remains available at normal speed.");

        long before = run.NowUs;
        run.Speed = 8;
        run.Advance(30, yieldAfterStep: Yield);
        Check.That(run.NowUs > before && run.NowUs <= before + 100_000,
            "The interface may yield only after a complete existing model step.");
        long pausedAt = run.NowUs;
        int pausedEvents = run.Events.Count;
        run.Paused = true;
        run.Advance(30, yieldAfterStep: Yield);
        Check.That(run.NowUs == pausedAt && run.Events.Count == pausedEvents,
            "Pause freezes a yielded frame without spending its retained fraction.");
        run.Paused = false;
        run.Speed = 1;
        for (int i = 0; i < 4; i++) run.Advance(0, yieldAfterStep: Yield);
        Check.That(run.NowUs > pausedAt && run.NowUs <= pausedAt + 100_000,
            "Reducing speed cannot release an accumulated catch-up run.");

        for (int i = 0; i < 2000 && !run.Finished; i++)
        {
            run.Speed = i % 2 == 0 ? 1 : 8;
            run.Advance((i % 3 + 1) / 60.0, yieldAfterStep: Yield);
        }
        Check.That(run.Finished && run.Events.SequenceEqual(baseline.Events) &&
            run.Machines.SequenceEqual(baseline.Machines) && run.Snapshot() == baseline.Snapshot(),
            "Yielded frames at changing speeds retain every event and the exact final archive state.");
    }

    private static void CheckStandby(Build build, Scenario scenario)
    {
        // Two individually usable devices share a source. Sample admission and
        // delivered status must agree with the controller's actual allocation.
        var design = AssemblyDesign.Standard();
        foreach (string id in new[] { "controller", "camera" })
        {
            var part = design.Get(id);
            var power = new PowerProfile(DemandWatts: 30, Priority: id == "controller" ? -2 : -1);
            design.Parts[Array.IndexOf(design.Parts, part)] = part with { Profile = part.Profile with { Power = power } };
        }
        scenario.Actors[0] = scenario.Actors[0] with { Local = true };
        Episode Start(int watts)
        {
            var supply = build.Assembly with { Battery = build.Assembly.Battery with { OutputWatts = watts } };
            var version = build with { Assembly = supply, Design = design };
            return Episode.Load(Scenario.Write(new Catalog(2, [version])), Scenario.Write(scenario));
        }

        var denied = Start(40);
        var restored = Start(60);
        var actor = scenario.Actors[0].Actor;
        Check.That(denied.View(actor).Self is { Camera: false } &&
            denied.Machines[0].EnergyUj == build.Assembly.Battery.CapacityUj &&
            restored.View(actor).Self is { Camera: true } &&
            restored.Machines[0].EnergyUj == build.Assembly.Battery.CapacityUj - build.Assembly.SampleUj,
            "Denied standby cannot spend sample energy; restoring the shared budget admits exactly one draw.");
    }

    private static void CheckRoutes(Build build, Scenario scenario)
    {
        var actor = scenario.Actors[0];
        scenario.Goals[0] = scenario.Goals[0] with { RadiusM = 100, Function = FunctionKind.Radio };
        var installed = AssemblyDesign.Standard();
        var relay = installed with
        {
            Connections = [.. installed.Connections.Where(c => c.From != "radio" || c.Service != Service.Data),
                new("radio", "bus", "camera", "bus", Service.Data)]
        };
        Episode Run(AssemblyDesign design)
        {
            var battle = Episode.Load(Scenario.Write(new Catalog(2, [build with { Design = design }])),
                Scenario.Write(scenario with { DurationUs = 4_000_000 }));
            battle.Advance(1);
            var resumed = Episode.Resume(battle.Snapshot());
            battle.RunToEnd();
            resumed.RunToEnd();
            Check.That(battle.Events.SequenceEqual(resumed.Events), "Loading cannot create a second outage report.");
            return battle;
        }

        var healthy = Run(relay);
        var failed = Run(relay.Cut(relay.Connections.Single(c => c.Service == Service.Power && c.To == "camera")));
        Check.That(healthy.Results[0].Achieved && healthy.Events.Any(e => e.Kind == "accepted") &&
            !failed.Results[0].Achieved && !failed.Events.Any(e => e.Kind == "accepted") &&
            failed.View(actor.Actor).Self is { Camera: false },
            "An unpowered command relay cannot carry orders or satisfy a two-way goal. Return telemetry still works.");

        var off = Run(relay.Cut(relay.Connections.Single(c => c.Service == Service.Power && c.To == "controller")));
        Check.That(off.Events.Count(e => e.Kind == "sample.missed" && e.Source == actor.Vehicle) == 1 &&
            off.EventsFor(actor.Actor).All(e => e.Kind != "sample.missed") && off.View(actor.Actor).Self == null,
            "Log a controller outage once at startup without telling the operator why readings stopped.");
    }

    private static void CheckPower(JsonNode catalog, JsonNode scenario)
    {
        var build = catalog["Builds"]![0]!;
        var battery = build["Assembly"]!["Battery"]!;
        var radio = build["Radio"]!;
        var goal = scenario["Goals"]![0]!;
        scenario["DurationUs"] = 4_100_000;
        goal["RadiusM"] = 100;
        goal["Function"] = "Drive";
        Episode Start() => Episode.Load(catalog.ToJsonString(), scenario.ToJsonString());

        battery["OutputWatts"] = 30;
        var weak = Start();
        weak.RunToEnd();
        string actor = weak.Scenario.Actors[0].Actor;
        Check.That(!weak.Machines[0].Drive && !weak.Results[0].Achieved &&
            weak.View(actor).Self is { Drive: false } && !weak.Events.Any(e => e.Kind == "accepted"),
            "A drive requiring 40 W idle cannot move on 30 W.");

        battery["OutputWatts"] = 50;
        var shared = Start();
        shared.Advance(3);
        var pause = shared.Machines[0];
        shared.Advance(0.5); // 128 bytes of telemetry followed by 128 bytes of observations.
        Check.That(!pause.Drive && shared.Machines[0].Drive && shared.Machines[0].Pose == pause.Pose,
            "A 20 W transmission takes priority over movement.");
        shared.Advance(0.1);
        Check.That(shared.Machines[0].Pose != pause.Pose, "The accepted turn resumes without a new command.");

        radio["ReadingBytes"] = 768; // 1.5 s of transmission for each 1 s sample
        radio["LatencyUs"] = 0;
        var continuous = Start();
        continuous.RunToEnd();
        Check.That(!continuous.Results[0].Achieved && continuous.View(actor).Self is { Drive: false } &&
            continuous.Events.Any(e => e.Kind == "refused"),
            "An order based on older data must be refused when a continuous transfer prevents movement.");

        // At 4 s the first command arrives as the previous reading finishes.
        goal["Function"] = "Payload";
        scenario["Actors"]![0]!["Destination"] = scenario["Vehicles"]![0]!["Start"]!["Position"]!.DeepClone();
        battery["OutputWatts"] = 510;
        radio["CommandBytes"] = 512;
        radio["ReadingBytes"] = 896; // The two portions still occupy the transmitter for exactly 2 s.
        scenario["Live"] = new JsonObject { ["Bytes"] = 128, ["LifetimeUs"] = 3_000_000 };
        build["Camera"]!["Quality"] = 1;
        build["Camera"]!["RangeMeters"] = 1_000_000;
        battery["CapacityUj"] = 4 * 60_000_000 + 4 * 100_000 + 5_000_000;
        var drained = Start();
        drained.RunToEnd();
        string vehicle = drained.Machines[0].Vehicle;
        var instant = drained.Events.Where(e => e.Source == vehicle && e.TimeUs == 4_000_000).ToArray();
        Check.That(drained.Machines[0] is { EnergyUj: 0, Charges: 3 } &&
            instant.Any(e => e.Kind == "sent") && !instant.Any(e => e.Kind == "sending"),
            "A last-energy action must preserve completed traffic but cannot start another transmission.");
        battery["CapacityUj"] = 500_000_000;
        var busy = Start();
        busy.RunToEnd();
        Check.That(busy.Machines[0].Charges == 3 && busy.Results[0].Achieved,
            "A healthy, stocked payload still in recovery counts as functional.");
    }
}
