using System.Text.Json.Nodes;

namespace Nrtk;

static class DeviceChecks
{
    private sealed class Orders(params ActorAction[] orders) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply(call.Id.Cycle == 1 ? orders : [], "Выбор устройства"));
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is ArgumentException or InvalidDataException) { return; }
        throw new Exception("Invalid or ambiguous device configuration accepted.");
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var basis = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var actor = scenario.Actors[0] with { Local = true, CanDrive = false, Program = new("device", "1", External: true) };
        var other = scenario.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false };
        var at = new Placement(actor.Vehicle, "Пара", 1, new(new(40, 80), 0));
        var setup = scenario with
        {
            Seed = 1, DurationUs = 6_000_000, Actors = [actor, other],
            Vehicles = [at, new(other.Vehicle, basis.Id, 1, new(new(54, 80), 0))]
        };
        var design = AssemblyDesign.Standard();
        var loose = new Part("eye", PartTemplates.Create(PartKind.Camera), null, null, new(3, 2, 1));
        var second = new Part("second", PartTemplates.Create(PartKind.Module) with
            { Functions = [FunctionKind.Payload] }, "hull", "deck", default);
        Connection[] Cable(string id) =>
        [
            new("battery", "out", id, "in", Service.Power, false, id + "-power"),
            new("controller", "bus", id, "bus", Service.Control, false, id + "-control"),
            new(id, "bus", "controller", "bus", Service.Data, false, id + "-data")
        ];
        var light = new EffectProfile(new("Свет", 2_500_000, 3_000_000, 1), new("Свет", 1, 1),
            new(0, 0, 2, new(2_000_000, 1, 1)));
        var direct = light with { Load = new("Жетон", 1, 1), Impact = new(1, 0) };
        var build = basis with
        {
            Id = at.BuildId, Camera = new(1e9, 1, .5, .1),
            Design = design with
            {
                Parts = [.. design.Parts, loose, second],
                Connections = [.. design.Connections, .. Cable("eye"), .. Cable("second")]
            },
            Sensors = [new(SensorChannel.Visual, Part: "camera"), new(SensorChannel.Visual, Part: "eye"),
                new(SensorChannel.Radar, Part: "eye")],
            Payloads = [new("payload", direct, 2, 13), new("payload", light, 1), new("second", light, 2, 17)]
        };
        build.Validate();
        var dual = build with
        {
            Design = build.Design with { Parts = [.. design.Parts, loose, second with
                { Profile = second.Profile with { Functions = [FunctionKind.Payload, FunctionKind.Camera] } }] },
            Sensors = [.. build.Sensors, new(SensorChannel.Visual, Part: second.Id)]
        };
        dual.Validate();
        bool Fits(Build variant)
        {
            variant = variant with { Version = 2 };
            variant.Validate();
            return new Catalog(2, [dual, variant]).Interchangeable(
                WorkOrder.Model(dual, second.Id), WorkOrder.Model(variant, second.Id));
        }
        Check.That(Fits(dual) &&
            !Fits(dual with { Payloads = [.. dual.Payloads[..^1], dual.Payloads[^1] with { ShotUj = 18 }] }) &&
            !Fits(dual with { Sensors = [.. dual.Sensors[..^1], dual.Sensors[^1] with { Channel = SensorChannel.Heat }] }),
            "A replacement module must match both its own load and receiver, regardless of its generic part kind.");
        Reject(() => (build with { Sensors = [new(SensorChannel.Visual)] }).Validate());
        Reject(() => (build with { Sensors = [.. build.Sensors, build.Sensors[0]] }).Validate());
        Reject(() => (build with { Payloads = [] }).Validate());
        Reject(() => (build with { Payloads = [.. build.Payloads, build.Payloads[0]] }).Validate());
        Reject(() => (build with { Payloads = [build.Payloads[0]] }).Validate());
        Reject(() => new BattleUnit(actor.Side, at with { Charges = 1 }, build, new Terrain()));
        Reject(() => new BattleUnit(actor.Side, at with { PayloadCharges = [new("second", "Свет", 3)] }, build, new Terrain()));

        Episode Start(Build b, Orders orders, Scenario? initial = null)
        {
            var e = Episode.Load(Scenario.Write(new Catalog(2, [b, basis])), Scenario.Write(initial ?? setup));
            e.Bind(actor.Actor, orders);
            return e;
        }
        using var watch = Start(build, new());
        var view = watch.View(actor.Actor);
        Check.That(view.Observations.Select(o => o.Part).SequenceEqual(["camera", "eye", "eye"]) &&
            view.Self!.EnergyUj == build.Assembly.Battery.CapacityUj - 2 * build.Assembly.SampleUj,
            "Each physical receiver pays once, even with two channels. Both visual observations keep their origin.");
        foreach (var service in new[] { "data", "control", "power" })
        {
            using var cut = Start(build, new());
            cut.CutLine(at.Vehicle, "eye-" + service);
            cut.Advance(1);
            Check.That(cut.View(actor.Actor).Observations is [{ Part: "camera" }] &&
                cut.Inspect(at.Vehicle).Devices.Single(d => d.Part == "eye").Problem != null,
                "A loose camera needs all three live services. Cutting its line must leave the other camera online.");
        }
        var cargo = build with { Design = build.Design.Move("eye", "hull", "spare", default, cargo: true) };
        using var stowed = Start(cargo, new());
        Check.That(stowed.View(actor.Actor).Observations is [{ Part: "camera" }] &&
            stowed.Machines[0].EnergyUj == build.Assembly.Battery.CapacityUj - build.Assembly.SampleUj,
            "A connected cargo camera cannot make a measurement.");

        var radio = build with
        {
            Sensors = [new(SensorChannel.Radio, Part: "camera"), new(SensorChannel.Radio, Part: "eye")]
        };
        var empty = new Orders();
        using var bursts = Start(radio, empty, setup with
        {
            IntervalUs = 500_000, Actors = [actor, other with { Local = false }]
        });
        bursts.Advance(.5);
        using var continuation = Episode.Resume(bursts.Snapshot());
        continuation.Bind(actor.Actor, empty);
        bursts.Advance(.5);
        continuation.Advance(.5);
        Check.That(bursts.View(actor.Actor).Observations is [{ Part: "camera" }, { Part: "eye" }] &&
            continuation.Snapshot() == bursts.Snapshot(),
            "A burst is captured once per receiver and survives a checkpoint between sampling boundaries.");

        ActorAction Use(string? part, string? load, double x = 51) => new()
        {
            Command = new(FunctionKind.Payload, new(x, 80)) { Part = part, Load = load }
        };
        var orders = new Orders(Use(null, null), Use("payload", null), Use("missing", "Свет"),
            Use("payload", "Жетон"), Use("payload", "Свет"), Use("second", "Свет"));
        using var battle = Start(build, orders);
        battle.Advance(2);
        var status = battle.Inspect(at.Vehicle).Devices.Where(d => d.Function == FunctionKind.Payload).ToArray();
        Check.That(battle.Events.Count(e => e.Kind == "accepted") == 2 &&
            battle.Events.Count(e => e.Kind == "refused") == 4 &&
            status.Select(d => d.Charges).SequenceEqual([1, 1, 1]) &&
            status.All(d => d.BusyUntilUs == 4_000_000) &&
            watch.Machines[0].EnergyUj - battle.Machines[0].EnergyUj ==
                2_000_000 * build.Drive.IdleWatts + 4 * build.Assembly.SampleUj + 30 &&
            battle.View(actor.Actor).Self!.LastResult is { Accepted: true, Part: "second", Load: "Свет" },
            "Unknown and ambiguous addresses spend nothing. One cooldown covers both loads on the first device.");
        var saved = battle.Snapshot();
        using var resumed = Episode.Resume(saved);
        resumed.Bind(actor.Actor, orders);
        var old = JsonNode.Parse(saved)!;
        old["Format"] = 5;
        old["Units"]![0]!["Equipment"]!.AsObject().Remove("Stocks");
        try
        {
            Episode.Resume(old.ToJsonString());
            throw new Exception("An older archive cannot resume with invented stock.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("формат 6")) { }
        var corrupt = JsonNode.Parse(saved)!;
        corrupt["Units"]![0]!["Equipment"]!["Stocks"]![0]!["Part"] = "second";
        Reject(() => Episode.Resume(corrupt.ToJsonString()));
        void RejectPending(Action<JsonArray, JsonNode> edit)
        {
            var altered = JsonNode.Parse(saved)!;
            var pending = altered["Effects"]!.AsArray();
            var id = pending[0]!["Command"]!["Id"]!.GetValue<long>();
            var receipt = altered["Delivery"]!["Received"]!.AsArray()
                .Single(r => r!["Message"]!["Id"]!.GetValue<long>() == id)!;
            edit(pending, receipt);
            Reject(() => Episode.Resume(altered.ToJsonString()));
        }
        RejectPending((pending, _) => pending.Add(pending[0]!.DeepClone()));
        RejectPending((pending, _) => pending[0]!["DueUs"] = pending[0]!["DueUs"]!.GetValue<long>() + 1);
        RejectPending((pending, _) => pending[0]!["Command"]!["Part"] = "second");
        RejectPending((pending, _) => pending[0]!["Command"]!["Target"]!["X"] = 52);
        RejectPending((_, receipt) => receipt["Result"]!["Action"]!["Accepted"] = false);
        RejectPending((_, receipt) => receipt.Parent!.AsArray().Remove(receipt));
        battle.RunToEnd();
        resumed.RunToEnd();
        Check.That(resumed.Snapshot() == battle.Snapshot() && battle.Events.Count(e => e.Kind == "zone.start") == 1,
            "A resumed delayed effect retains the chosen load. No repeated expense or second application.");

        // Legacy senders omit selectors. A radio delay shifts the delivery instant
        // relative to issuance, and cutting power afterwards cannot recall a launch.
        var single = basis with
        {
            Id = at.BuildId, Effect = light,
            Design = design with { Connections = design.Connections.Select(c =>
                c.To == "payload" && c.Service == Service.Power ? c with { Line = "feed" } : c).ToArray() }
        };
        var remote = new Orders(Use(null, null));
        using var launched = Start(single, remote, setup with { Actors = [actor with { Local = false }, other] });
        launched.Advance(2);
        var accepted = launched.Events.Single(e => e.Kind == "accepted");
        launched.CutLine(at.Vehicle, "feed");
        using var afterCut = Episode.Resume(launched.Snapshot());
        afterCut.Bind(actor.Actor, remote);
        launched.RunToEnd();
        afterCut.RunToEnd();
        Check.That(accepted.TimeUs > 1_000_000 && !afterCut.Machines[0].Payload &&
            afterCut.Events.Single(e => e.Kind == "zone.start").TimeUs == accepted.TimeUs + light.Delivery.DelayUs &&
            afterCut.Snapshot() == launched.Snapshot(),
            "A launch stays paid even when the device has no power at restore.");

        using var unavailable = Start(build, new(Use("second", "Свет")));
        unavailable.CutLine(at.Vehicle, "second-control");
        unavailable.Advance(2);
        Check.That(unavailable.Machines[0] is { Payload: true, Charges: 5 } &&
            unavailable.View(actor.Actor).Self!.LastResult is { Accepted: false, Part: "second" },
            "Losing the selected device cannot redirect a request to the other available light.");
        var tool = light with { Load = new("Резец", 1, 1), Impact = new(0, 0, WorkReachM: 12) };
        var tools = build with { Payloads = [new("payload", tool, 1), new("second", tool, 1)] };
        var work = new Orders(Use("second", "Резец"));
        using var clearing = Start(tools, work, setup with
        {
            Sites = [new("wall", SiteKind.Rubble, new(new(51, 80), 1, 2))]
        });
        clearing.Advance(2);
        using var interrupted = Episode.Resume(clearing.Snapshot());
        interrupted.Bind(actor.Actor, work);
        interrupted.CutLine(at.Vehicle, "second-control");
        interrupted.RunToEnd();
        clearing.RunToEnd();
        Check.That(clearing.Fields.ActiveSites.Count == 0 && interrupted.Fields.ActiveSites.Count == 1 &&
            interrupted.Events.Count(e => e.Kind == "work.interrupted") == 1 && interrupted.Machines[0].Charges == 1,
            "Only the actual tool can finish paid work. Losing it cannot switch tools or refund the stock.");

        // The tool and the independent light both start at 1 s and resolve at 3.5 s.
        var pair = build with { Payloads = [new("payload", light, 1), new("second", tool, 1)] };
        var reference = actor with { Program = ProgramSpec.Reference };
        Episode Operate(Build b, ActorProfile op) => Episode.Load(Scenario.Write(new Catalog(2, [b, basis])),
            Scenario.Write(setup with { Actors = [op, other], Sites = clearing.Scenario.Sites }));
        using var directed = Operate(pair, reference with { FieldTarget = new(51, 80, 1) });
        directed.RunToEnd();
        Check.That(directed.EventsFor(actor.Actor).Single(e => e.Request != null).Request is { Part: "second", Load: "Резец" } &&
            directed.Fields.ActiveSites.Count == 0 && directed.Machines[0].Charges == 1 &&
            directed.Events.All(e => e.Kind != "zone.start"),
            "A configured work point selects the real tool, never the first light or a substitute after depletion.");
        using var noTool = Operate(build, reference with { Directive = new("Работай 51 80 1") });
        noTool.RunToEnd();
        Check.That(noTool.EventsFor(actor.Actor).All(e => e.Request == null) && noTool.Machines[0].Charges == 5,
            "An engineering instruction does not fire other loads at the work site.");
        var contact = new Contact(actor.Vehicle, 0, new(51, 80), 1);
        var sample = directed.View(actor.Actor).Self! with { SampleUs = 0 };
        var toolsOnly = sample with { Devices = [new("second", FunctionKind.Payload, "Резец", 1, 0, null, 12)] };
        var observed = new ActorView(actor.Actor, 0, toolsOnly, 0, contact, 0);
        Check.That(Operators.Decide(reference, observed).Request == null &&
            Operators.Decide(reference, observed with
            {
                Self = toolsOnly with { Devices = [.. toolsOnly.Devices, new("payload", FunctionKind.Payload, "Жетон", 1, 0, null)] }
            }).Request is { Part: "payload", Load: "Жетон" },
            "Even a contact at the exact site can only select a non-engineering load.");
        var both = new Orders(Use("payload", "Свет", 47), Use("second", "Резец"));
        void Exchange(string part, long durationUs, bool interrupts)
        {
            const string depot = "Склад", spare = "Смена";
            using var swapping = Start(pair, both, setup with
            {
                Sites = clearing.Scenario.Sites,
                Boards = [new(actor.Side, depot, [], [])],
                Terminals = [new(at.Vehicle, at.Vehicle, "radio", 4096, Addresses: [at.Vehicle, actor.Actor, depot]),
                    new(other.Vehicle, other.Vehicle, "radio", 4096, Addresses: [other.Vehicle, other.Actor])],
                Permissions = [new(new(actor.Actor, PermissionKind.IssueStock, depot, Scope: spare))],
                People = [new("Мастер", actor.Side, false, true, 1, 1)],
                WorkSites = [new("Пост", actor.Side, 1)],
                WorkOrders = [new("Обмен", "Пост", at.Vehicle, part, WorkKind.Replace, durationUs, spare)],
                Stock = [new(spare, depot, spare, StockKind.Module, Spare: new(spare, WorkOrder.Model(pair, part), 9))],
                SupplyRoutes = [new(depot, at.Vehicle, true, 1, 750_000, 1_000_000)],
                Deliveries = [new(0, actor.Actor, new("1", depot, spare, at.Vehicle))]
            });
            swapping.Advance(2);
            Check.That(swapping.Fields.Work is [{ Part: "second" }] && swapping.Machines[0].Charges == 0 &&
                swapping.Jobs is [{ Stage: WorkStage.Working }], "Both operations are paid before the exchange.");
            swapping.Advance(1);
            using var copy = Episode.Resume(swapping.Snapshot());
            copy.Bind(actor.Actor, both);
            swapping.RunToEnd();
            copy.RunToEnd();
            var exchange = copy.Events.Single(e => e.Kind == "work-end");
            Check.That(copy.PartState(at.Vehicle, part) is { Serial: spare, Durability: 9 } &&
                copy.Events.Single(e => e.Kind == "zone.start").TimeUs == 3_500_000 &&
                copy.Machines[0].Charges == 0 && copy.Snapshot() == swapping.Snapshot(),
                "A paid light survives an exchange and resume exactly once, with no material refunded.");
            var result = copy.Events.Single(e => e.Kind is "work.interrupted" or "work.done");
            Check.That(copy.Fields.ActiveSites.Count == (interrupts ? 1 : 0) &&
                result.Kind == (interrupts ? "work.interrupted" : "work.done") &&
                result.TimeUs == (interrupts ? exchange.TimeUs : 3_500_000) &&
                (durationUs != 1_000_000 || exchange.TimeUs == 3_500_000),
                "Only replacing the working tool before completion interrupts the job.");
        }
        Exchange("second", 500_000, true);
        Exchange("payload", 500_000, false);
        Exchange("second", 1_000_000, false); // 1.75 s of service at the configured fatigue and sleep debt.

        var unit = new BattleUnit(actor.Side, at with
        {
            PayloadCharges = [new("payload", "Жетон", 0), new("second", "Свет", 1)]
        }, build, new Terrain());
        Check.That(unit.Equipment.Refill(StockKind.Light, 2, out _) == 1 &&
            unit.Equipment.Capture().Stocks.Select(s => s.Charges).SequenceEqual([0, 1, 2]),
            "Resupply is limited by matching stock capacity, independent of other empty slots.");
    }
}
