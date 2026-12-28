namespace Nrtk;

static class AirCarrierChecks
{
    private const string Small = "Малый";

    private static void GiveOrder(Episode run)
    {
        run.Paused = true;
        run.SetDirective("Пилот", new("Действуй"));
        run.Paused = false;
    }

    private sealed class RetryRelease : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            var release = new Request(FunctionKind.Drive, new(110, 80))
                { Flight = new(AirMode.Hover, 1, 1, LaunchAction.Release) };
            return ValueTask.FromResult(new ProgramReply(call.Id.Cycle is 1 or 4 ? [new() { Command = release }] : [],
                "Две явные команды отделения"));
        }
    }

    public static void Run()
    {
        var template = Scenario.Read<Scenario>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "pass.json")));
        var air = FieldCatalog.All.Where(p => p.Domain == FieldDomain.Air).ToArray();
        var carriers = air.Where(p => p.Kit == KitKind.Carrier).Select(p => FieldCatalog.Create(p)).ToArray();
        var saka = FieldCatalog.Create(air.Single(p => p.SourceId == "air-saka" && p.Variant == "Дневной"));
        var mother = FieldCatalog.Create(air.Single(p => p.SourceId == "air-bm24"));
        string id = template.Vehicles[0].Vehicle;
        Episode Start(Build source, LaunchMount? mount, PartCondition[]? conditions = null,
            Func<Scenario, Scenario>? edit = null)
        {
            var actor = template.Actors[0] with { Local = true, CanUsePayload = false };
            var attached = actor with
            {
                Actor = "Пилот", Vehicle = Small, Charter = "Жди", CruiseAltitudeM = 9, Feeds = [new(Small, Live: true)],
                Flight = new(AirMode.Hover, 1, 1, LaunchAction.Release)
            };
            var input = template with
            {
                PlayerSide = actor.Side, DurationUs = 8_000_000,
                Actors = [attached, actor with { CanDrive = source.Flight != null,
                    Flight = source.Flight == null ? null : source.Flight.Hover != null ?
                    new(AirMode.Hover, 2, 1, LaunchAction.Vertical) : new(AirMode.Wing, 13, 1, LaunchAction.Runway),
                    Destination = new(110, 80) },
                    template.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false }],
                Vehicles = [new(Small, saka.Id, saka.Version, new(new(5, 50), 0)) { Mount = mount },
                    new(id, source.Id, source.Version, new(new(20, 80), 0)) { Conditions = conditions ?? [] },
                    new(template.Vehicles[1].Vehicle, saka.Id, saka.Version, new(new(143, 82), 0))],
                Goals = [template.Goals[0] with { Function = FunctionKind.Camera, Vehicles = [id] }, template.Goals[1] with { Function = FunctionKind.Camera }]
            };
            return Episode.Load(Scenario.Write(new Catalog(2, [source, saka])), Scenario.Write(edit?.Invoke(input) ?? input));
        }

        Check.That(carriers.Length == 6, "Exercise all six flying carriers.");
        foreach (var source in carriers)
        {
            var socket = source.Design.AirMounts(id).Single();
            using var run = Start(source, socket);
            run.Advance(2);
            var parent = run.Machines[1];
            var child = run.Machines[0];
            Check.That((parent.Z > 0 || parent.Pose.Position.X > 20) &&
                child.Flight?.Carrier == id && Math.Abs(child.Z - parent.Z - socket.Offset.Z) < 1e-8 &&
                child.Pose.Position.DistanceTo(parent.Pose.Position) < 1e-8,
                "The mounted aircraft follows its actual socket through flight or runway motion, even when listed first.");
            run.Advance(3);
            GiveOrder(run);
            run.Advance(1);
            Check.That(run.Events.Single(e => e.Kind == "release").TimeUs == 6_000_000 &&
                run.Machines[0].Flight is { Carrier: null } && run.Machines[1].Z > 0,
                "SAKA releases from each deployed flying carrier.");
        }

        var seat = mother.Design.AirMounts(id).Single();
        using var loaded = Start(mother, seat);
        MountedData(loaded.Scenario, mother, saka);
        MountedPower(loaded.Scenario, mother, saka);
        using var empty = Start(mother, null);
        Check.That(loaded.RequestMechanical(id, new(seat.Cradle!, MechanicalAction.Release)) != null,
            "An occupied release module cannot be dropped with its aircraft still attached.");
        loaded.Advance(2);
        empty.Advance(2);
        var watts = mother.Flight!.Hover!.Reference.Watts;
        double kg = saka.Design.ReferenceKg + saka.Design.LoadKg;
        double delta = (watts.Full - watts.Empty) * kg / mother.Design.CapacityKg + kg * 9.81 / mother.Flight.UpEfficiency;
        long Extra() => empty.Machines[1].EnergyUj - loaded.Machines[1].EnergyUj;
        Check.That(Math.Abs(Extra() - delta * 1e6) <= 1, "Hover and ascent each account for the child's mass once.");
        using var saved = Episode.Resume(loaded.Snapshot());
        loaded.Advance(1);
        saved.Advance(1);
        GiveOrder(loaded);
        GiveOrder(saved);
        loaded.Advance(1);
        empty.Advance(2);
        long spent = Extra();
        Check.That(loaded.Events.Single(e => e.Kind == "release").TimeUs == 4_000_000 &&
            loaded.Machines[0].Flight is { Carrier: null, Mode: AirMode.Hover, Speed: 2, Climb: 1 } &&
            Math.Abs(loaded.Machines[0].Z - loaded.Machines[1].Z - seat.Offset.Z) < 1e-8,
            "SAKA inherits the BM-24's speed and climb at release, not its own requested speed.");
        loaded.RunToEnd();
        empty.RunToEnd();
        saved.RunToEnd();
        Check.That(Math.Abs(Extra() - spent) <= 1 && !loaded.Events.Any(e => e.Kind == "contact") &&
            loaded.Snapshot() == saved.Snapshot(),
            "Release ends the carrier's extra draw immediately and replays exactly.");

        using var disabled = Start(mother, seat, [new(seat.Cradle!, OutageUntilUs: 4_500_000)]);
        disabled.Advance(3);
        GiveOrder(disabled);
        disabled.RunToEnd();
        Check.That(disabled.Events.Count(e => e.Source == Small && e.Kind == "refused") == 1 &&
            disabled.Machines[0].Flight is { Outcome: not null } status && status.Carrier == id &&
            !disabled.Events.Any(e => e.Kind == "release"),
            "An offline cradle cannot open. Restoring it creates no fresh request.");

        var d = mother.Design;
        const string replacement = "Гнездо 2";
        var copy = mother with { Design = d with
        {
            Parts = [.. d.Parts.Select(p => p.Id == seat.Cradle ? p with { Id = replacement } : p)],
            Connections = [.. d.Connections.Select(c => c.To == seat.Cradle ?
                c with { To = replacement, Line = c.Service.ToString() } : c)]
        } };
        var renamed = copy.Design.AirMounts(id).Single();
        using var custom = Start(copy, renamed);
        custom.Advance(3);
        GiveOrder(custom);
        custom.RunToEnd();
        Check.That(renamed.Cradle == replacement && custom.Events.Count(e => e.Kind == "release") == 1,
            "A copied module's binding follows the selected physical part.");

        foreach (var service in new[] { Service.Power, Service.Control })
        {
            using var open = Start(copy, renamed);
            open.Advance(2);
            open.CutLine(id, service.ToString());
            using var withoutLine = Episode.Resume(open.Snapshot());
            GiveOrder(withoutLine);
            withoutLine.RunToEnd();
            Check.That(withoutLine.Machines[0].Flight?.Carrier == id &&
                withoutLine.Events.Any(e => e.Source == Small && e.Kind == "refused"),
                "A missing power or control wire blocks the real release after restoring a climb.");
        }

        void Reject(Build source, LaunchMount candidate, string reason = "узел отделения", Func<Scenario, Scenario>? edit = null)
        {
            try { using var invalid = Start(source, candidate, edit: edit); }
            catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
            throw new InvalidOperationException("An invalid carrier mounting was accepted.");
        }
        Reject(copy, seat);
        Reject(mother, seat with { Offset = new(0, 0, 5) });
        Reject(mother, seat with { Guide = new(100, 2, 1, 10), LengthM = 2 });
        Reject(mother with { Design = d with { CapacityKg = d.LoadKg + kg / 2 } }, seat, "грузоподъёмность");
        Reject(mother, seat, "уже занят", s => s with
        {
            Vehicles = [.. s.Vehicles, s.Vehicles[0] with { Vehicle = "Второй", Side = s.PlayerSide }]
        });
        Reject(mother, seat, "способ отделения", s => s with
        {
            Vehicles = [s.Vehicles[0], s.Vehicles[1] with { Mount = seat with { Carrier = Small } }, s.Vehicles[2]]
        });
        Reject(saka with { Id = "Наблюдатель" }, seat);

        var ground = FieldCatalog.All.Where(p => p.Domain == FieldDomain.Ground && p.Kit == KitKind.Carrier)
            .Select(p => FieldCatalog.Create(p)).ToArray();
        Check.That(ground.Length == 6, "Exercise all six ground carriers.");
        foreach (var source in ground)
        {
            var socket = source.Design.AirMounts(id).Single();
            using var run = Start(source, socket);
            run.Advance(1);
            GiveOrder(run);
            run.Advance(2);
            Check.That(run.Events.Single(e => e.Kind == "release").TimeUs == 2_000_000 &&
                run.Machines[0].Flight is { Carrier: null, Mode: AirMode.Hover } && run.Machines[0].Z > socket.Offset.Z,
                "SAKA must release and climb from the selected ground socket.");
        }

        var truck = ground[0];
        var fixedSeat = truck.Design.AirMounts(id).Single();
        var plain = fixedSeat with { Cradle = null };
        var rail = plain with { Guide = new(40, 2, 1, 10), LengthM = 4, Offset = new(0, 2, 2) };
        Reject(truck, plain);
        Reject(truck, rail with { Guide = new(0, 2, 1, 10) }, "мощность");
        Reject(truck, fixedSeat with { Offset = new(0, 0, 5) });
        Reject(truck, rail with { Cradle = fixedSeat.Cradle });
        Reject(truck, fixedSeat, "уже занят", s => s with
        {
            Vehicles = [.. s.Vehicles, s.Vehicles[0] with { Vehicle = "Второй", Side = s.PlayerSide }]
        });

        var simpleCarrier = Scenario.Read<Catalog>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json"))).Builds[0];
        using var simple = Start(simpleCarrier, plain with { Offset = new(0, 0, 2) });
        GiveOrder(simple);
        simple.Advance(2);
        Check.That(simple.Machines[0].Flight is { Carrier: null, Mode: AirMode.Hover },
            "A plain ground mount remains usable on carriers without a dedicated release module.");

        using var bypass = Start(truck, rail);
        GiveOrder(bypass);
        bypass.RunToEnd();
        Check.That(bypass.Events.Count(e => e.Kind == "refused" && e.Source == Small) == 1 &&
            bypass.Machines[0].Flight?.Carrier == id && !bypass.Events.Any(e => e.Kind == "release"),
            "A direct release cannot bypass a guide.");

        PartCondition[] outage = [new(fixedSeat.Cradle!, OutageUntilUs: 2_000_000)];
        using var retry = Start(truck, fixedSeat, outage, s => s with
        {
            Actors = [s.Actors[0] with { Program = new("pilot", "1", External: true) }, .. s.Actors.Skip(1)]
        });
        retry.Bind("Пилот", new RetryRelease());
        retry.Advance(3);
        Check.That(retry.Events.Single(e => e.Kind == "refused" && e.Source == Small).TimeUs == 1_000_000 &&
            retry.Machines[0].Flight?.Carrier == id, "Recovery alone must leave the aircraft attached.");
        using var replay = Episode.Resume(retry.Snapshot());
        replay.Bind("Пилот", new RetryRelease());
        retry.RunToEnd();
        replay.RunToEnd();
        Check.That(retry.Events.Single(e => e.Kind == "release").TimeUs == 4_000_000 &&
            retry.Snapshot() == replay.Snapshot(), "A fresh request opens the repaired ground cradle once.");

        // The guide is powered by the drive independently of the release module.
        using var mixed = Start(truck, rail,
            [new(truck.Design.Owner(FunctionKind.Drive)!.Id, OutageUntilUs: 3_000_000),
                new(fixedSeat.Cradle!, OutageUntilUs: 7_000_000)], s => s with
        {
            Actors = [s.Actors[0] with { Flight = s.Actors[0].Flight! with { Launch = LaunchAction.Guide } },
                .. s.Actors.Skip(1)],
            Vehicles = [.. s.Vehicles, s.Vehicles[0] with { Vehicle = "Второй", Side = s.PlayerSide,
                Mount = rail with { Offset = new(0, -2, 2) } },
                s.Vehicles[0] with { Vehicle = "Третий", Side = s.PlayerSide, Mount = fixedSeat }]
        });
        var start = mixed.Machines[0].Pose;
        GiveOrder(mixed);
        mixed.Advance(3);
        Check.That(mixed.Machines[0].Pose == start && mixed.Machines[0].Flight?.Active == LaunchAction.Guide,
            "A guide with no drive power holds the aircraft in place.");
        mixed.RunToEnd();
        Check.That(mixed.Events.Single(e => e.Kind == "release") is { Source: Small, TimeUs: 5_000_000 } &&
            mixed.Machines.Count(m => m.Flight?.Carrier == id) == 2,
            "A ground carrier supports two independent rails alongside the occupied release module.");
    }

    private static void MountedData(Scenario input, Build parent, Build child)
    {
        string carrier = input.Vehicles[1].Vehicle;
        var read = input.Actors[1];
        var setup = input with
        {
            Actors = [input.Actors[0], read with { Feeds = [.. read.Feeds, new(Small)] }, input.Actors[2]],
            Resources = [new("линия", 1024)]
        };

        // Two local data edges occupy two of the three radio socket slots.
        // The controller's own bus still participates in a wired transfer.
        var radio = child.Design.Owner(FunctionKind.Radio)!;
        var ports = radio.Profile.Ports.Select(p => p.Services.Contains(Service.Data)
            ? p with { BytesPerSecond = 80, Slots = 3 } : p);
        var bounded = radio with { Profile = radio.Profile with { Ports = [.. ports] } };
        child = child with { Design = child.Design with
            { Parts = [.. child.Design.Parts.Select(p => p == radio ? bounded : p)] } };
        Build[] ready = [parent, child];
        setup = setup.ExplicitNetwork(ready);
        var from = setup.Terminals.Single(t => t.Vehicle == Small);
        var to = setup.Terminals.Single(t => t.Vehicle == carrier);
        var wire = setup.LinkMedia(from, to, ready).Single(m => m.Line != null);
        var link = new TransportLink("с борта", from.Id, to.Id, ["линия"], 1024, 0, Line: wire.Line);
        var wired = setup.PutLink(null, link, ready);
        Episode Start(Scenario plan) => Episode.Load(Scenario.Write(new Catalog(2, ready)), Scenario.Write(plan));
        using var unplugged = Start(setup);
        using var run = Start(wired);
        Check.That(!unplugged.Connection(Small, carrier) && run.Connection(Small, carrier) &&
            !run.Connection(carrier, Small) && wire.Limit == 80, "A mount confers no link. Use the declared direction and port rate.");
        run.Advance(3);
        using var replay = Episode.Resume(run.Snapshot());
        GiveOrder(run);
        GiveOrder(replay);
        run.Advance(1);
        using var after = Episode.Resume(run.Snapshot());
        after.RunToEnd();
        run.RunToEnd();
        replay.RunToEnd();
        Check.That(!run.Connection(Small, carrier) && run.View(read.Actor).Peers.Single().ReceivedUs == 3_200_000 &&
            run.Events.Single(e => e.Kind == "interrupted").TimeUs == 4_000_000 &&
            run.Snapshot() == replay.Snapshot() && run.Snapshot() == after.Snapshot(),
            "At 80 B/s two 128-byte readings arrive before separation. Interrupt the third exactly at release.");

        using var delayed = Start(wired with { Links = [link with { LatencyUs = 1_000_000 }] });
        delayed.Advance(3);
        GiveOrder(delayed);
        delayed.RunToEnd();
        Check.That(delayed.View(read.Actor).Peers.Single().ReceivedUs == 4_200_000,
            "A completed transmission retains its declared latency after release.");
        var backup = link with { Id = "эфир", Line = null };
        using var alternate = Start(wired.PutLink(null, backup, ready));
        alternate.Advance(3);
        GiveOrder(alternate);
        alternate.RunToEnd();
        Check.That(alternate.Connection(Small, carrier) && alternate.View(read.Actor).Peers.Single().ReceivedUs > 4_000_000,
            "Fresh reports can use a separately declared radio path after release.");

        // A reverse radio link has a different sender and independent air
        // resource but uses the same radio bus as the occupied mount cable.
        var both = wired with
        {
            Resources = [.. wired.Resources, new("радио", 1024)],
            Actors = [wired.Actors[0] with { Feeds = [.. wired.Actors[0].Feeds, new(carrier)] }, wired.Actors[1], wired.Actors[2]]
        };
        var back = new TransportLink("обратно", to.Id, from.Id, ["радио"], 1024, 0);
        using var shared = Start(both.PutLink(null, back, ready));
        shared.Advance(2);
        Check.That(shared.Connection(carrier, Small) && shared.Connection(Small, carrier) &&
            shared.View(read.Actor).Peers.Length + shared.View(input.Actors[0].Actor).Peers.Length == 1,
            "Two distinct transport resources cannot double the physical port rate.");

        var seat = setup.Vehicles[0].Mount!;
        var offline = setup.Vehicles[1] with { Conditions = [new(seat.Cradle!, OutageUntilUs: 2_000_000)] };
        using var failure = Start(wired with { Vehicles = [setup.Vehicles[0], offline, setup.Vehicles[2]] });
        Check.That(!failure.Connection(Small, carrier), "Disabled release hardware also disconnects its cable.");
        failure.Advance(2);
        Check.That(failure.Connection(Small, carrier), "The existing attached cable works again after repair.");

        void Reject(TransportLink invalid)
        {
            try { wired.PutLink(null, invalid, ready); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("An unavailable cable was offered twice.");
        }
        Reject(link with { Id = "дубликат" });
        Reject(link with { Id = "назад", From = to.Id, To = from.Id,
            Line = setup.LinkMedia(to, from, ready).Single(m => m.Line != null).Line });
        var detached = wired with { Vehicles = [setup.Vehicles[0] with { Mount = null }, .. setup.Vehicles.Skip(1)] };
        try { using var invalid = Start(detached); }
        catch (InvalidDataException e) when (e.Message.Contains(link.Id)) { return; }
        throw new InvalidOperationException("A stale cable requires its actual carrier and craft.");
    }

    private static void MountedPower(Scenario scenario, Build carrier, Build child)
    {
        var first = scenario.Vehicles[0];
        var parent = scenario.Vehicles[1];
        var mount = first.Mount!;
        var route = carrier.Design.ControllerFeeds(child.Design, []).Single();
        var fed = first with { Mount = mount with { Feed = route } };
        Episode Start(Placement craft, PartCondition[]? conditions = null)
        {
            var setup = scenario with
            {
                Vehicles = [craft, parent with { Conditions = conditions ?? [] }, scenario.Vehicles[2]]
            };
            return Episode.Load(Scenario.Write(new Catalog(2, [carrier, child])), Scenario.Write(setup));
        }

        void Reject(Connection invalid)
        {
            try { using var episode = Start(first with { Mount = mount with { Feed = invalid } }); }
            catch (InvalidDataException e) when (e.Message.Contains("выход питания")) { return; }
            throw new InvalidOperationException("An impossible controller supply was accepted.");
        }
        Reject(route with { To = "drive" });
        Reject(route with { BreakOnDetach = false });
        Reject(route with { FromPort = "missing" });

        using var local = Start(first);
        using var switched = Start(fed);
        local.Advance(3);
        switched.Advance(3);
        using var saved = Episode.Resume(switched.Snapshot());
        var supply = new ControllerFeed(parent.Vehicle, 2);
        double emptyKg = carrier.Design.MassKg(carrier.Design.Root.Id);
        double cargoKg = child.Design.MassKg(child.Design.Root.Id);
        Check.That(local.Inspect(Small).Feed == null && switched.Inspect(Small).Feed == supply &&
            saved.Inspect(Small).Feed == supply && saved.Inspect(parent.Vehicle).OnBoardKg == emptyKg + cargoKg,
            "Inspection shows the actual switched input and the attached aircraft's mass once after resume.");
        long Extra() => local.Machines[1].EnergyUj - switched.Machines[1].EnergyUj;
        long Saved() => switched.Machines[0].EnergyUj - local.Machines[0].EnergyUj;
        long localAtThree = local.Machines[0].EnergyUj;
        Check.That(Extra() == 6_000_000 && Saved() == Extra(),
            "Only the carrier pays the controller's 2 W while attached.");
        foreach (var run in new[] { local, switched, saved })
        {
            GiveOrder(run);
            run.Advance(1);
            Check.That(run.Inspect(Small).Feed == null && run.Inspect(parent.Vehicle).OnBoardKg == emptyKg,
                "Release removes the live feed and the aircraft's mass from inspection immediately.");
        }
        Check.That(switched.Events.Single(e => e.Kind == "release").TimeUs == 4_000_000 &&
            Extra() == 8_000_000 && Saved() == Extra(), "The final connected second has one payer.");
        local.RunToEnd();
        switched.RunToEnd();
        saved.RunToEnd();
        Check.That(Extra() == 8_000_000 && Saved() == Extra() && saved.Snapshot() == switched.Snapshot(),
            "Release restores the local input and replay preserves source debits.");

        // After the initial sample the parent has 1.25 J at a 5 W total draw.
        using var low = Start(fed, [new(route.From, EnergyUj: 2_250_000)]);
        low.Advance(1);
        var fallback = low.Inspect(Small);
        Check.That(fallback.Feed is { Watts: 0 } && fallback.Unavailable[FunctionKind.Controller] == null,
            "A mounted input without a grant is distinct from a controller working on local power.");
        Check.That(low.Events.Single(e => e.Kind == "depleted").TimeUs == 250_000 &&
            child.Assembly.Battery.CapacityUj - low.Machines[0].EnergyUj == 3_500_000,
            "After the cutoff the child pays for 0.75 s of control and two local samples.");

        using var dry = Start(fed with { Conditions = [new("battery", EnergyUj: 0)] });
        dry.Advance(3);
        var controller = dry.Inspect(Small);
        Check.That(controller.Feed == supply && controller.Unavailable[FunctionKind.Controller] == null &&
            dry.Machines[0] is { EnergyUj: 0, Drive: false, Camera: false },
            "The switched input powers the pilot without charging the battery or powering the camera and drive.");
        GiveOrder(dry);
        dry.Advance(1);
        double height = dry.Machines[0].Z;
        var released = dry.Inspect(Small);
        Check.That(dry.Events.Single(e => e.Kind == "release").TimeUs == 4_000_000 &&
            dry.Machines[0].Flight is { Carrier: null } && released.Feed == null &&
            released.Unavailable[FunctionKind.Controller] != null,
            "The child loses the carrier supply at release.");
        dry.Advance(1);
        Check.That(!dry.Machines[0].Drive && dry.Machines[0].Z < height, "No powered flight after separation.");

        using var fault = Start(fed, [new(mount.Cradle!, OutageUntilUs: 2_000_000)]);
        fault.Advance(3);
        Check.That(fault.Machines[0].EnergyUj - localAtThree == 2_000_000,
            "The disabled cradle supplies nothing until recovery, then takes over the controller.");

        SharedOutlet(scenario.Map, child);
    }

    private static void SharedOutlet(string map, Build craft)
    {
        var terrain = new Terrain(map);
        var ground = Scenario.Read<Catalog>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json"))).Builds[0];
        var route = ground.Design.ControllerFeeds(craft.Design, []).Single();
        var source = ground.Design.Get(route.From);
        var start = new Pose(new(20, 80), 0);
        foreach (bool limitPort in new[] { false, true })
        {
            // Reserve the motor's 460 W before the external consumers. Either
            // the source or one shared outlet limits the remaining grant to 2 W.
            var ports = source.Profile.Ports.Select(p => p.Id == route.FromPort ?
                p with { Watts = limitPort ? 462 : 600, Slots = 7 } : p);
            var battery = source with { Profile = source.Profile with { Ports = [.. ports] } };
            var design = ground.Design with { Parts = [.. ground.Design.Parts.Select(p => p == source ? battery : p)] };
            var supply = ground.Assembly.Battery with { OutputWatts = limitPort ? 510 : 462 };
            var parent = ground with { Design = design, Assembly = ground.Assembly with { Battery = supply } };
            var carrier = new BattleUnit("Север", new("Носитель", parent.Id, parent.Version, start), parent, terrain);
            BattleUnit Mounted(string id, int y)
            {
                var seat = new LaunchMount(carrier.Vehicle, new(0, y, 2), 1, 1, Feed: route);
                var child = new BattleUnit("Север", new(id, craft.Id, craft.Version, start) { Mount = seat }, craft, terrain);
                child.Position = carrier.Position.Then(seat.Offset);
                return child;
            }
            var first = Mounted("А", -2);
            var second = Mounted("Б", 2);
            Launches.Validate([second, first, carrier], terrain);
            foreach (var u in new[] { second, carrier, first }) u.Allocate().Consume(1_000_000, 0);
            Check.That(carrier.Equipment.EnergyUj == supply.CapacityUj - 2_000_000 &&
                first.Equipment.EnergyUj == craft.Assembly.Battery.CapacityUj &&
                second.Equipment.EnergyUj == first.Equipment.EnergyUj - 2_000_000,
                "One source and outlet serve riders in stable ID order, each refused controller stays local.");
            Check.That(!design.ControllerFeeds(craft.Design, [route, route]).Any(),
                "Two external and five internal consumers fill seven physical slots.");
        }
    }
}
