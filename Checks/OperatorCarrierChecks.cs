namespace Nrtk;

static class OperatorCarrierChecks
{
    private const string Pilot = "Исполнитель",Head = "Командир",Child = "Малый",Parent = "Атлас";
    private static readonly Point Place = new(20,80);
    private sealed class Orders(LaunchMount mount) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call,CancellationToken token)
        {
            OperatorProgram? program = (call.Input.NowUs/1_000_000) switch
            {
                0 => new(OperatorProgramKind.CarrierOperation,Child)
                    { Destination = Place,Flight = new(AirMode.Hover,0,1,LaunchAction.Release) },
                2 => new(OperatorProgramKind.Land,Child)
                    { Destination = Place,Flight = new(AirMode.Hover,0,-1) },
                4 => new(OperatorProgramKind.Stop,Child) { Destination = Place },
                6 => new(OperatorProgramKind.CarrierOperation,Child)
                    { Flight = new(AirMode.Hover,0,0,LaunchAction.Receive) { ReceiveMount = mount } },
                _ => null
            };
            long revision = call.Input.NowUs/2_000_000+1;
            return ValueTask.FromResult(new ProgramReply(program == null ? [] :
                [new() { OperatorOrder = new(Pilot,"носитель",revision,program) }],
                "Явные выпуск, снижение, остановка и приём на исходное известное крепление"));
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Scenario",file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var child = FieldCatalog.Create(FieldCatalog.All.Single(p => p.SourceId == "air-saka" && p.Variant == "Дневной"));
        foreach (var carrier in FieldCatalog.All.Where(p => p.Domain == FieldDomain.Ground && p.Kit == KitKind.Carrier)
            .Select(p => FieldCatalog.Create(p)))
        {
            var socket = carrier.Design.AirMounts(Parent).Single();
            var pilot = basis.Actors[0] with
            {
                Actor = Pilot,Vehicle = Child,Local = true,CanUsePayload = false,TypedOrdersOnly = true,
                Role = ActorRole.Onboard,Superior = Head,Feeds = [new(Child,Live:true)],Addresses = [new(Head)],Charter = ""
            };
            var head = pilot with { Actor = Head,CanDrive = false,Superior = null,Role = ActorRole.Commander,
                Program = new("fixed-carrier-orders","1",External:true),Addresses = [new(Pilot)] };
            var scenario = basis with
            {
                Mode = DecisionMode.Comparison,DurationUs = 12_000_000,
                Actors = [head,pilot,basis.Actors[0] with { Local = true,CanDrive = false,CanUsePayload = false,TypedOrdersOnly = true },
                    basis.Actors[1] with { Local = true,CanDrive = false,CanUsePayload = false,TypedOrdersOnly = true }],
                Vehicles = [new(Child,child.Id,child.Version,new(Place,0)) { Mount = socket },
                    new(Parent,carrier.Id,carrier.Version,new(Place,0)),
                    new(basis.Vehicles[1].Vehicle,child.Id,child.Version,new(new(143,82),0))],
                Goals = [basis.Goals[0] with { Function = FunctionKind.Camera,Vehicles = [Parent] },
                    basis.Goals[1] with { Function = FunctionKind.Camera }]
            };
            using var game = Episode.Load(Scenario.Write(new Catalog(2,[carrier,child])),Scenario.Write(scenario));
            game.Bind(Head,new Orders(socket));
            var initial = game.Machines.Single(m => m.Vehicle == Child);
            var damage = Scenario.Write(game.Inspect(Child).Damage);
            game.Advance(7);
            var hovering = game.Machines.Single(m => m.Vehicle == Child);
            Check.That(hovering.Flight is { Carrier: null,Mode: AirMode.Hover,Speed: 0,Climb: 0 } &&
                hovering.Pose.Position.DistanceTo(initial.Pose.Position) <= 1e-6 && Math.Abs(hovering.Z-initial.Z) <= 1e-6 &&
                Math.Abs(hovering.Pose.Heading-initial.Pose.Heading) <= 1e-6,
                $"{carrier.Id}: explicit typed release, descent and stop reach the real fixed socket without position steering or a snap.");
            game.Advance(4);
            var final = game.Machines.Single(m => m.Vehicle == Child);
            Check.That(final.Flight?.Carrier == Parent && final.Pose == hovering.Pose && Math.Abs(final.Z-hovering.Z) <= 1e-12 &&
                Scenario.Write(game.Inspect(Child).Damage) == damage &&
                game.View(Pilot).OperatorOrders.Any(o => o.Order.Revision == 4 && o.Stage == OperatorOrderStage.Completed) &&
                game.View(Head).OperatorReports.Any(r => r.Revision == 4 && r.Stage == OperatorOrderStage.Completed),
                $"{carrier.Id}: normal typed delivery/admission receives the physically aligned intact aircraft, does not move it, and returns actual completion.");
        }
    }
}
