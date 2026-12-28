namespace Nrtk;

static class MechanicalControlChecks
{
    private const FunctionKind Kind = FunctionKind.Mechanics;
    private const string Winch = "Лебёдка 1", Load = "Груз 1";

    private sealed class Orders(params Request[] requests) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) => ValueTask.FromResult(
            new ProgramReply(call.Id.Cycle == 1 ? [.. requests.Select(r => new ActorAction { Command = r })] : [], "Механизмы"));
    }

    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var basis = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var actor = pass.Actors[0] with { Local = true, CanDrive = false, Directive = new($"Перемести {Winch} 1,5") };
        var setup = pass with { Actors = [actor, pass.Actors[1] with { Local = true, Charter = "Жди" }] };
        Secondary(setup, basis);
        string id = actor.Actor, car = actor.Vehicle;
        var design = AssemblyDesign.Standard();
        var winch = new Part(Winch, PartTemplates.Create(PartKind.Winch), "hull", "deck", new(0, 0, 1));
        var load = new Part(Load, PartTemplates.Create(PartKind.Cargo), Winch, "hook", default, Cargo: true);
        var build = basis with
        {
            Design = design with
            {
                Parts = [.. design.Parts, winch, load],
                Connections = [.. design.Connections,
                    new("battery", "out", Winch, "in", Service.Power, Line: "лебёдка"),
                    new("controller", "bus", Winch, "bus", Service.Control)]
            }
        };
        string catalog = Scenario.Write(new Catalog(2, [build]));
        setup = setup with { Vehicles = [setup.Vehicles[0] with { Start = new(new(40, 80), 0) }, setup.Vehicles[1]] };
        Episode Start(Scenario s) => Episode.Load(catalog, Scenario.Write(s));
        using var unassigned = Start(setup);
        unassigned.Advance(2);
        Check.That(unassigned.View(id).Self is { Mechanisms.IsEmpty: true, Control.Mechanics.Number: 0 } &&
            unassigned.EventsFor(id).All(e => e.Request == null), "Payload authority cannot move a winch.");
        var assigned = setup with
        {
            Functions = [new(car, Kind, id)], Permissions = [new(new(id, PermissionKind.Candidate, car, Kind))]
        };
        void Reject(Scenario other)
        {
            try { using var invalid = Start(other); }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid mechanics role or objective.");
        }
        Reject(assigned with { Permissions = [] });
        Reject(assigned with { Goals = [assigned.Goals[0] with { Function = Kind }, assigned.Goals[1]] });
        Check.That(!Enum.GetValues<PartKind>().Any(k => AssemblyDesign.Supports(k, Kind)),
            "Mechanisms are a control assignment, not a physical function.");
        using var run = Start(assigned);
        Telemetry State() => run.View(id).Self!;
        Check.That(State().Mechanisms.Any(m => m is { Part: Load, Cargo: true, CanPlace: true, Releasable: true }) &&
            State().Mechanisms.Any(m => m is { Part: "camera", Cargo: false, Releasable: true }) &&
            State().Mechanisms.All(m => m.Part is not ("generator" or "hull" or "controller")),
            "Report removable equipment, including non-cargo modules, without exposing loose objects or fixed parts.");
        run.Advance(2);
        Check.That(State().LastResult is { Part: Winch, Accepted: false } && run.Inspect(car).Mechanics.Active == null,
            "The winch has enough travel but its load would cross the ground. Reject at physical admission.");
        run.SetDirective(id, new($"Перемести {Winch} 0,5"));
        run.CutLine(car, "лебёдка");
        run.Advance(2);
        Check.That(State().Mechanisms.Single(m => m.Part == Winch) is
            { Active: MechanicalAction.Move, Offset: 0, Waiting: true } &&
            State().LastResult is { Part: Winch, Accepted: true } &&
            run.EventsFor(id).Last(e => e.Request != null).Request!.Mechanical?.Target == .5,
            "An accepted move can still wait for actuator power. Parse decimal commas and part names with spaces.");
        run.SetDirective(id, new($"Отмени операцию {Winch}"));
        run.Advance(2);
        Check.That(run.Inspect(car).Mechanics.Active == null && State().LastResult is { Accepted: true, Part: Winch },
            "Cancellation uses the intact controller even with no power at the winch.");
        using var place = Start(assigned);
        place.SetDirective(id, new($"Установи {Load}"));
        place.Advance(2);
        Check.That(place.View(id).Self!.Mechanisms.Any(m => m is { Part: Load, Active: MechanicalAction.Place }) &&
            place.Inspect(car).Design.OnBoard(Load), "Placing retains the load until the end of travel.");
        using var copy = Episode.Resume(place.Snapshot());
        copy.Advance(5);
        place.Advance(5);
        Check.That(copy.Snapshot() == place.Snapshot() && !copy.Inspect(car).Design.OnBoard(Load) &&
            copy.View(id).Self!.Mechanisms.All(m => m.Part != Load) && copy.Events.Count(e => e.Kind == "accepted") == 1,
            "Resume the winch job without repeating or reporting the detached load.");
        var relay = basis.StandaloneRelay(kit: true);
        var kit = relay.Design;
        var stowed = kit.Get("node-3") with { Parent = Winch, Mount = "hook", Local = default };
        relay = relay with
        {
            Design = kit with
            {
                Parts = [.. kit.Parts.Where(p => p.Id != stowed.Id), winch, stowed],
                Connections = [.. kit.Connections, .. build.Design.Connections.Where(c => c.To == Winch)]
            }
        };
        using var nodes = Episode.Load(Scenario.Write(new Catalog(2, [relay, basis])), Scenario.Write(assigned with
        {
            Vehicles = [assigned.Vehicles[0] with { BuildId = relay.Id }, assigned.Vehicles[1]]
        }));
        var options = nodes.View(id).Self!.Mechanisms;
        Check.That(options.All(m => m.Part != stowed.Id) && !options.Single(m => m.Part == Winch).Releasable &&
            options.Single(m => m.Part == "battery").Releasable &&
            nodes.RequestMechanical(car, new(Winch, MechanicalAction.Release))?.Contains("узла") == true &&
            nodes.RequestMechanical(car, new(Winch, MechanicalAction.Move, .1)) == null,
            "Stowed nodes cannot be released via their actual parent. Other attachments and powered movement remain available.");

        using var external = Start(assigned with
        {
            Actors = [actor with { Program = new("hoist", "1", External: true) }, setup.Actors[1]]
        });
        var move = new Request(Kind, default) { Mechanical = new(Winch, MechanicalAction.Move, .25) };
        external.Bind(id, new Orders(new(Kind, default), move with { Function = FunctionKind.Payload },
            move with { Sensor = new("camera", false) }, move with { Mechanical = new("controller", MechanicalAction.Release) }, move));
        external.Advance(2);
        Check.That(external.Events.Count(e => e.Kind == "refused") == 4 &&
            external.Inspect(car).Design.Get(Winch).Offset == .25 && external.Inspect(car).Design.OnBoard("controller"),
            "Malformed requests and a fixed mount fail. A distinct well-formed program command moves the joint.");
    }

    private static void Secondary(Scenario setup, Build basis)
    {
        const string second = "Второй резерв";
        var cargo = FieldCatalog.Create(FieldCatalog.All.Single(p => p.SourceId == "gnom" && p.Variant == "Грузовой"));
        var a = setup.Actors[0] with
        {
            Feeds = [new(second)], CanUsePayload = false, Directive = new($"Машина {second}; Освободи cargo")
        };
        var b = a with { Actor = "Водитель", Vehicle = second, CanDrive = true, Directive = null, Charter = "Жди" };
        setup = setup with
        {
            Vehicles = [.. setup.Vehicles, new(second, cargo.Id, cargo.Version, new(new(45, 80), 0))],
            Goals = [setup.Goals[0] with { Vehicles = [a.Vehicle] }, setup.Goals[1]],
            Actors = [a, b, setup.Actors[1]],
            Functions = [new(second, Kind, a.Actor)], Permissions = [new(new(a.Actor, PermissionKind.Candidate, second, Kind))],
            Links = [new("up", a.Vehicle, second, ["up"], 512, 500_000), new("down", second, a.Vehicle, ["down"], 512, 0)],
            Resources = [new("up", 512), new("down", 512)]
        };
        using var run = Episode.Load(Scenario.Write(new Catalog(2, [basis, cargo])), Scenario.Write(setup));
        Check.That(run.View(a.Actor).Peers.IsEmpty && run.View(b.Actor).Self!.Mechanisms.IsEmpty,
            "The assigned operator must await delivery. The local driver has no mechanics grant.");
        run.Advance(2);
        var order = run.EventsFor(a.Actor).Single(e => e.Request != null);
        Check.That(order.Request is { Vehicle: second, Assignment: 1, Mechanical.Action: MechanicalAction.Release } &&
            order.Input!.Peers.Single().State.Mechanisms.Any(m => m is { Part: "slide", Joint.Axis: JointAxis.Slide,
                Releasable: false }) && run.Inspect(second).Mechanics.Active == null, "The command is still in transit.");
        using var revoked = Episode.Resume(run.Snapshot());
        revoked.SetControl(second, Kind, false);
        revoked.SetControl(second, Kind, true);
        revoked.Advance(5);
        Check.That(revoked.Events.Any(e => e.Kind == "refused" && e.Detail.Contains("Назначение")) &&
            revoked.Inspect(second).Design.OnBoard("cargo"), "Reassignment never refreshes a command in transit.");
        using var restored = Episode.Resume(run.Snapshot());
        restored.Advance(2);
        var peer = restored.View(a.Actor).Peers.Single().State;
        Check.That(peer.LastResult is { Part: "cargo", Accepted: true } &&
            peer.Mechanisms.Any(m => m is { Part: "cargo", Active: MechanicalAction.Release }) &&
            peer.Mechanisms.Single(m => m.Part == "slide").Offset > 0 &&
            restored.View(b.Actor).Self is { Mechanisms.IsEmpty: true, LastResult: null } &&
            restored.View(a.Actor).Self!.Mechanisms.IsEmpty,
            "Only the authorized secondary feed reports the advancing slide and its receipt.");
        restored.Advance(10);
        Check.That(!restored.Inspect(second).Design.OnBoard("cargo") &&
            restored.View(a.Actor).Peers.Single().State.Mechanisms.All(m => m.Part != "cargo") &&
            restored.Events.Count(e => e.Kind == "accepted") == 1 &&
            restored.Events.All(e => e.Kind != "intervention"), "Real cargo leaves once, through the command channel.");
    }
}
