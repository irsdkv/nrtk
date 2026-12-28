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
        SensorOrders(setup, build, basis, dual);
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
        ScannerContinuity(setup, radio, basis, Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 2));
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

    private static void ScannerContinuity(Scenario pair, Build radio, Build basis, Build rig)
    {
        var actor = pair.Actors[0] with { Program = ProgramSpec.Reference, CanUsePayload = false };
        var other = pair.Actors[1] with { Local = false };
        string id = actor.Actor, vehicle = actor.Vehicle;
        const string depot = "Склад", spare = "Замена";
        var catalog = Scenario.Write(new Catalog(2, [radio, basis]));
        var listening = pair with { IntervalUs = 250_000, Actors = [actor, other] };
        var setup = listening with
        {
            Boards = [new(actor.Side, depot, [], [])],
            Terminals = [new(vehicle, vehicle, "radio", 4096, Addresses: [vehicle, id, depot]),
                new(other.Vehicle, other.Vehicle, "radio", 4096, Addresses: [other.Vehicle]),
                new(other.Actor, "", "", 4096, Addresses: [other.Actor], Station: new(new(50, 82, 1), other.Side, new()))],
            Permissions = [new(new(id, PermissionKind.IssueStock, depot, Scope: spare))],
            People = [new("Мастер", actor.Side, false, true, 1, 1)],
            WorkSites = [new("Пост", actor.Side, 1)],
            WorkOrders = [new("Обмен", "Пост", vehicle, "camera", WorkKind.Replace, 1_000_000, spare)],
            Stock = [new(spare, depot, spare, StockKind.Module, Spare: new(spare, WorkOrder.Model(radio, "camera"), 9))],
            SupplyRoutes = [new(depot, vehicle, true, 1, 750_000, 1_000_000)],
            Deliveries = [new(0, id, new("1", depot, spare, vehicle))]
        };
        foreach (int rate in new[] { 512, 256 })
        {
            using var run = Episode.Load(catalog, Scenario.Write(setup with
            {
                Resources = [new("link", rate)], Links = [new("live", other.Vehicle, other.Actor, ["link"], rate, 0)]
            }));
            run.Advance(3.25);
            var saved = run.Snapshot();
            var pending = JsonNode.Parse(saved)!["Units"]![0]!["Intercepts"]!;
            Check.That(pending["camera"]![other.Vehicle]!["SampleUs"]!.GetValue<long>() == 3_000_000 &&
                pending["eye"]![other.Vehicle]!["SampleUs"]!.GetValue<long>() == 3_000_000,
                "Both receivers recorded the same burst before replacement.");
            using var resumed = Episode.Resume(saved);
            resumed.Advance(.75);
            Check.That(resumed.Events.Single(e => e.Kind == "work-end").TimeUs == 3_500_000 &&
                resumed.PartState(vehicle, "camera").Serial == spare, "The receiver was exchanged between samples.");
            var seen = resumed.View(id).Observations;
            Check.That(rate == 512 ? seen is [{ Part: "eye", SampleUs: 3_000_000 }] :
                seen is [{ Part: "camera", SampleUs: 3_500_000 }, { Part: "eye", SampleUs: 3_000_000 }],
                $"The new receiver can report only a fresh burst. Actual at {rate}: {Scenario.Write(seen)}");
        }

        using var switched = Episode.Load(catalog, Scenario.Write(listening with
        {
            Actors = [actor with { Directive = new("Выключи датчик camera") }, other],
            Functions = [new(vehicle, FunctionKind.Camera, id)],
            Permissions = [new(new(id, PermissionKind.Candidate, vehicle, FunctionKind.Camera))]
        }));
        switched.Advance(.25);
        Check.That(switched.Inspect(vehicle).Devices.Single(d => d.Part == "camera").Enabled == false,
            "The first scanner was turned off during the burst.");
        switched.SetDirective(id, new("Включи датчик camera"));
        switched.Advance(.75);
        Check.That(switched.View(id).Observations is [{ Part: "eye", SampleUs: 0 }] &&
            switched.Inspect(vehicle).Devices.Single(d => d.Part == "camera").Enabled,
            "Turning a scanner back on before payment cannot restore its old burst or affect a second scanner.");

        var powered = rig with { Id = radio.Id, Version = 1, Camera = radio.Camera, Sensors = [radio.Sensors[0]] };
        using var brief = Episode.Load(Scenario.Write(new Catalog(2, [powered, basis])), Scenario.Write(listening));
        brief.Advance(.25);
        Check.That(JsonNode.Parse(brief.Snapshot())!["Units"]![0]!["Intercepts"]!["camera"] != null,
            "The powered scanner captured a burst.");
        brief.SetExternalPower(vehicle, false);
        brief.Advance(.25);
        brief.SetExternalPower(vehicle, true);
        brief.Advance(.5);
        Check.That(brief.View(id) is { Self.Camera: true, Observations.Count: 0 },
            "A short power cut discards the pending burst even if the scanner pays for the next sample.");
    }

    private static void SensorOrders(Scenario pair, Build build, Build basis, Build dual)
    {
        const FunctionKind sensors = FunctionKind.Camera;
        var actor = pair.Actors[0] with
        {
            Program = ProgramSpec.Reference, CanManageNodes = true, Directive = new("Выключи датчик eye")
        };
        string id = actor.Actor, car = actor.Vehicle;
        var receive = basis with
        {
            Sensors = [new(SensorChannel.Radio, Automatic: new(Classify: 1))], Camera = build.Camera
        };
        var parts = build.Design.Parts.Select(p => p.Id == "eye"
            ? p with { Profile = p.Profile with { Power = new(DemandWatts: 4) } } : p).ToArray();
        var powered = build with { Design = build.Design with { Parts = parts } };
        string catalog = Scenario.Write(new Catalog(2, [powered, receive]));
        var initial = pair with { Actors = [actor, pair.Actors[1]], DurationUs = 12_000_000 };
        var candidate = new PermissionKey(id, PermissionKind.Candidate, car, sensors);
        var setup = initial with { Functions = [new(car, sensors, id)], Permissions = [new(candidate)] };
        Episode Start(Scenario s) => Episode.Load(catalog, Scenario.Write(s));
        Reject(() => Start(setup with { Permissions = [] }));
        using var unassigned = Start(initial);
        using var local = Start(setup);
        Check.That(local.View(actor.Actor).Self!.Devices.All(d => d.Enabled) &&
            local.View(pair.Actors[1].Actor).Observations is [{ Type: "Измерительное излучение" }],
            "Both receivers start enabled. A third party can detect the active measurement.");
        unassigned.Advance(2);
        local.Advance(2);
        var state = local.View(id);
        Check.That(unassigned.AssignmentsFor(car).Camera.Actor == null &&
            unassigned.View(id).Self!.Control!.Camera.Number == 0 && unassigned.EventsFor(id).All(e => e.Request == null) &&
            state.Self is { Camera: true, LastResult: { Part: "eye", Accepted: true }, Control.Camera.Actor: not null } &&
            state.Self.Devices.Single(d => d.Part == "eye") is { Enabled: false, Problem: not null } &&
            state.Observations is [{ Part: "camera" }] && local.View(pair.Actors[1].Actor).Observations.Count == 0 &&
            local.Machines[0].EnergyUj - unassigned.Machines[0].EnergyUj == 4_000_000 + build.Assembly.SampleUj,
            "Node and payload rights grant no camera control. Only the addressed receiver stops emitting, sampling and drawing power.");
        local.SetDirective(id, new("Выключи датчик camera"));
        local.Advance(2);
        var blank = local.View(id);
        Check.That(!blank.Self!.Camera && blank.Observations.Count == 0 && blank.Contact!.SampleUs < blank.Self.SampleUs,
            "With both sensors off the controller still sends telemetry. The last estimate continues to age.");
        var corrupt = JsonNode.Parse(local.Snapshot())!;
        corrupt["Units"]![0]!["Equipment"]!["SensorsOff"]![0] = "payload";
        Reject(() => Episode.Resume(corrupt.ToJsonString()));
        using var resumed = Episode.Resume(local.Snapshot());
        resumed.Advance(2);
        Check.That(!resumed.View(id).Self!.Camera && resumed.EventsFor(id).Count(e => e.Request != null) == 2,
            "Switch state and one-shot memory survive loading.");
        resumed.SetDirective(id, new("Включи датчик eye"));
        resumed.Advance(2);
        var active = resumed.View(id);
        Check.That(active.Self!.LastResult is { Accepted: true, Part: "eye" } &&
            active.Observations is [{ Part: "eye" }, { Part: "eye" }] &&
            active.Self.Devices.Single(d => d.Part == "camera").Enabled == false,
            "The intact controller switches one powered sensor back on independently.");
        using var cut = Episode.Resume(local.Snapshot());
        cut.CutLine(car, "eye-control");
        cut.SetDirective(id, new("Включи датчик eye"));
        cut.Advance(2);
        Check.That(cut.View(id).Self is { LastResult.Accepted: false, Camera: false } &&
            !cut.View(id).Self!.Devices.Single(d => d.Part == "eye").Enabled,
            "A disconnected control path cannot leave an unapproved switch-on in the power plan.");

        var dualSetup = setup with { Actors = [actor with { Directive = new("Выключи датчик second") }, pair.Actors[1]] };
        using var shared = Episode.Load(Scenario.Write(new Catalog(2, [dual, receive])), Scenario.Write(dualSetup));
        shared.Advance(2);
        var statuses = shared.View(id).Self!.Devices.Where(d => d.Part == "second").ToArray();
        Check.That(statuses.Any(d => d.Function == sensors && !d.Enabled) &&
            statuses.Any(d => d.Function == FunctionKind.Payload && d.Problem == null),
            "Turning off a sensor leaves the other function of a shared module available.");

        var remote = pair.Actors[0] with { Local = false };
        var down = new ActorAction { Command = new(sensors, default) { Sensor = new("eye", false) } };
        var link = setup with { Actors = [remote, pair.Actors[1]] };
        using var malformed = Start(setup with { Actors = pair.Actors });
        malformed.Bind(id, new Orders(new ActorAction { Command = new(sensors, default) },
            new ActorAction { Command = down.Command! with { Function = FunctionKind.Payload } }));
        malformed.Advance(1);
        Check.That(malformed.Events.Count(e => e.Kind == "refused") == 2 &&
            malformed.Inspect(car).Devices.All(d => d.Enabled),
            "An empty sensor request or a toggle sent under payload authority must not reach another function.");
        using var delayed = Start(link);
        delayed.Bind(id, new Orders(down));
        delayed.Advance(1);
        using var inFlight = Episode.Resume(delayed.Snapshot());
        inFlight.Bind(id, new Orders(down));
        inFlight.Advance(4);
        Check.That(inFlight.Events.Single(e => e.Kind == "accepted").TimeUs > 1_000_000 &&
            inFlight.View(id).Self!.LastResult is { Accepted: true, Part: "eye" } &&
            inFlight.View(id).Observations is [{ Part: "camera" }],
            "An external program uses the ordinary delayed channel for both command and feedback, including mid-flight resume.");
        var next = actor with { Actor = "Смена", CanUsePayload = false, CanManageNodes = false,
            Directive = new($"Передай датчики {car} / Смена") };
        using var handover = Start(link with
        {
            Actors = [.. link.Actors, next],
            Permissions = [new(candidate), new(candidate with { Actor = next.Actor }),
                new(new(next.Actor, PermissionKind.ManageFunction, car, sensors))]
        });
        handover.Bind(id, new Orders(down));
        handover.Advance(3);
        Check.That(handover.AssignmentsFor(car).Camera is { Number: 2, Actor: "Смена" } &&
            handover.Events.Any(e => e.Kind == "refused" && e.Detail.Contains("Назначение")) &&
            handover.View(id).Self!.Devices.Single(d => d.Part == "eye").Enabled,
            "A handover supersedes the frozen sender's stamp before remote command admission.");
    }
}
