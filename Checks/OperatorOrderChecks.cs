namespace Nrtk;

static class OperatorOrderChecks
{
    private sealed class Fixed(Func<long,ActorAction[]> choose) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call,CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply(choose(call.Input.NowUs/1_000_000),"Фиксированные решения проверки"));
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Scenario",file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var build = catalog.Get("Гранит",1);
        PreparedMachine Machine(string side,string actor,string vehicle,Point point,bool drive) => new(
            new(side,actor,vehicle,new(110,80),drive,false,10_000_000,true)
            { Role = ActorRole.Onboard,TypedOrdersOnly = true,Charter = "Доставляй флаг; Иди 110 80" },build,new(point,0));
        var plan = PreparedTeams.Compose(basis with
        {
            Map = Terrain.City,Mode = DecisionMode.Comparison,DurationUs = 50_000_000,
            Mail = new(MessageBytes:64,LifetimeUs:100_000_000,MaxPending:128),EndWhen = null,
            Goals = [new("Север",new(80,80),3,FunctionKind.Drive),new("Юг",new(80,80),3,FunctionKind.Drive)]
        },[Machine("Север","Штаб","Штабная",new(20,105),false),
            Machine("Север","Оператор","Машина",new(20,80),true),
            Machine("Юг","Соперник","Чужая",new(130,80),false)],"Штаб","Соперник");
        plan = plan with { Actors = [.. plan.Actors.Select(a => a.Actor == "Штаб"
            ? a with { Role = ActorRole.Commander,Program = new("fixed-orders","1",External:true) }
            : a.Actor == "Оператор" ? a with { Superior = "Штаб" } : a)] };
        Episode Start(Fixed program)
        {
            var battle = Episode.Load(Scenario.Write(catalog.ForScenario(plan)),Scenario.Write(plan));
            battle.Bind("Штаб",program);
            return battle;
        }
        OperatorOrder Move(string id,long revision,Point destination,int priority = 0) =>
            new("Оператор",id,revision,new(OperatorProgramKind.Move,"Машина") { Destination = destination },Priority:priority);
        ActorAction Issue(OperatorOrder order) => new() { OperatorOrder = order };
        var first = Move("маршрут",1,new(70,80),10);

        using (var idle = Start(new(_ => [])))
        {
            var at = idle.Machines.Single(m => m.Vehicle == "Машина").Pose.Position;
            idle.Advance(5);
            Check.That(idle.Machines.Single(m => m.Vehicle == "Машина").Pose.Position == at &&
                idle.Events.All(e => e.Request == null),"Typed operators with no orders ignore old charter routes and do not move or fire.");
            var equipment = idle.View("Штаб").OperatorEquipment;
            Check.That(equipment.Any(e => e.Vehicle == "Машина" && e.Mobile) && OperatorPrograms.Descriptions.Count == 20 &&
                OperatorPrograms.Descriptions.Select(d => d.Kind).Distinct().Count() == 20,
                "The permitted initial equipment and all twenty descriptions are available independently of a command.");
        }

        var sequence = new Fixed(t => t switch
        {
            0 => [Issue(first),Issue(new("Оператор","прибор",1,new(OperatorProgramKind.Observe,"Машина")
                { Part = build.SensorPart(build.Sensors[0]) }))],
            4 => [Issue(Move("низкий",1,new(40,80),1))],
            5 => [Issue(first)],
            6 => [Issue(first with { Program = first.Program! with { Destination = new(110,80) } })],
            7 => [Issue(new("Оператор","ошибка",1,new(OperatorProgramKind.Patrol,"Машина")
                { Route = [new(30,80)] },Priority:100))],
            10 => [Issue(new("Оператор","маршрут",2,Operation:OperatorOrderOperation.Cancel))],
            12 => [Issue(first)],
            _ => []
        });
        using var game = Start(sequence);
        game.Advance(6);
        var received = game.View("Оператор").OperatorOrders;
        Check.That(received.Any(o => o.Order.Id == "маршрут" && o.DeliveredUs > 0 && o.Stage == OperatorOrderStage.Running) &&
            received.Any(o => o.Order.Id == "прибор" && o.Stage == OperatorOrderStage.Running),
            "Movement and observation independently pass real transport and admission, occupying compatible functions.");
        Check.That(received.Any(o => o.Order.Id == "низкий" && o.Stage == OperatorOrderStage.Rejected) &&
            game.Machines.Single(m => m.Vehicle == "Машина").Pose.Position.X > 20 &&
            game.View("Штаб").OperatorReports.Any(r => r.Id == "маршрут" && r.DeliveredUs > 0 && r.ReceivedUs > r.AtUs),
            "A lower-priority conflict is rejected without preemption; actual movement and a separately delivered status confirm the accepted path.");
        var frozen = game.View("Оператор");
        using var resumed = Episode.Resume(game.Snapshot());
        resumed.Bind("Штаб",sequence);
        Check.That(resumed.View("Оператор") == frozen,"Typed state, revisions and received knowledge preserve value equality through a real snapshot.");
        game.Advance(10);
        resumed.Advance(10);
        foreach (var battle in new[] { game,resumed })
        {
            var records = battle.View("Оператор").OperatorOrders;
            Check.That(records.Count(o => o.Order.Id == "маршрут" && o.Order.Revision == 1) == 1 &&
                records.Any(o => o.Order.Id == "маршрут" && o.Order.Revision == 2 && o.Stage == OperatorOrderStage.Cancelled) &&
                !records.Any(o => o.Order.Id == "маршрут" && !OperatorPrograms.Terminal(o.Stage)),
                "Duplicate delivery keeps one execution; an old revision after cancellation cannot restart the program.");
            Check.That(!records.Any(o => o.Order.Id == "ошибка") && battle.EventsFor("Штаб").Any(e =>
                e.Kind == "action-refused" && e.Detail.Contains("другое содержание")),
                "Malformed patrols and changed content under the same revision are repairable refusals without replacing valid work.");
        }
        Check.That(game.Machines.Single(m => m.Vehicle == "Машина").Pose == resumed.Machines.Single(m => m.Vehicle == "Машина").Pose,
            "Restoration resumes accepted local movement without repeating the program or resetting its route.");
        var senderEvents = game.EventsFor("Штаб");
        Check.That(senderEvents.All(e => e.Kind != "operator-order-status") && game.View("Соперник").OperatorReports.IsEmpty &&
            game.View("Соперник").OperatorEquipment.All(e => e.Vehicle != "Машина"),
            "A sender sees status only after its return message; the opponent receives neither orders nor equipment.");
        Priority(Start,Move,Issue);
        Devices(plan,catalog,build);
        FireAdmission(plan,catalog,build);
        Adapter(Start);
        LateDecision(Start,first);
    }

    private static void Priority(Func<Fixed,Episode> start,Func<string,long,Point,int,OperatorOrder> move,
        Func<OperatorOrder,ActorAction> issue)
    {
        using var battle = start(new(t => t switch
        {
            0 => [issue(move("первый",1,new(100,80),3))],
            4 => [issue(move("второй",1,new(50,80),3))],
            _ => []
        }));
        battle.Advance(8);
        var records = battle.View("Оператор").OperatorOrders;
        Check.That(records.Any(o => o.Order.Id == "первый" && o.Stage == OperatorOrderStage.Superseded) &&
            records.Any(o => o.Order.Id == "второй" && o.Stage == OperatorOrderStage.Running),
            "Equal priority selects the later issue by one commander and supersedes only the conflicting drive program.");
    }

    private static void Devices(Scenario plan,Catalog catalog,Build build)
    {
        var payload = build.PayloadOptions()[0];
        var sensor = build.SensorPart(build.Sensors[0])!;
        var order = new OperatorOrder("Оператор","нагрузка",1,new(OperatorProgramKind.UsePayload,"Машина")
            { Part = payload.Part,Load = payload.Effect.Load.Name,Destination = new(65,80) });
        plan = plan with
        {
            Functions = [.. plan.Functions.Select(f => f.Vehicle == "Машина" && f.Function == FunctionKind.Payload
                ? f with { Actor = "Оператор" } : f)],
            Permissions = [.. plan.Permissions,new(new("Оператор",PermissionKind.Candidate,"Машина",FunctionKind.Payload))]
        };
        var script = new Fixed(t => t switch
        {
            0 => [new() { OperatorOrder = order },new() { OperatorOrder = new("Оператор","датчик",1,
                new(OperatorProgramKind.Configure,"Машина") { Part = sensor,Enabled = false }) }],
            2 => [new() { OperatorOrder = order with { Id = "занято",Priority = 100 } }],
            4 => [new() { OperatorOrder = order }],
            _ => []
        });
        using var game = Episode.Load(Scenario.Write(catalog.ForScenario(plan)),Scenario.Write(plan));
        game.Bind("Штаб",script);
        int before = game.Machines.Single(m => m.Vehicle == "Машина").Charges;
        game.Advance(12);
        var view = game.View("Оператор");
        Check.That(game.Machines.Single(m => m.Vehicle == "Машина").Charges == before-1 &&
            view.OperatorOrders.Any(o => o.Order.Id == "нагрузка" && o.Stage == OperatorOrderStage.Completed) &&
            view.OperatorOrders.Any(o => o.Order.Id == "занято" && o.Stage == OperatorOrderStage.Rejected),
            "A repeated typed payload order consumes one real charge and completes only after measured device recovery.");
        Check.That(view.Self!.Devices.Any(d => d.Part == sensor && !d.Enabled) &&
            view.OperatorOrders.Any(o => o.Order.Id == "датчик" && o.Stage == OperatorOrderStage.Completed),
            "Configure changes the real sampled sensor mode independently of payload use.");
    }

    private static void FireAdmission(Scenario plan,Catalog catalog,Build build)
    {
        var payload = build.PayloadOptions()[0];
        var valid = new OperatorOrder("Оператор","огонь",1,new(OperatorProgramKind.FireMode,"Машина")
            { Fire = FireSelection.Visible,Part = payload.Part,Load = payload.Effect.Load.Name });
        plan = plan with
        {
            Functions = [.. plan.Functions.Select(f => f.Vehicle == "Машина" && f.Function == FunctionKind.Payload
                ? f with { Actor = "Оператор" } : f)],
            Permissions = [.. plan.Permissions,new(new("Оператор",PermissionKind.Candidate,"Машина",FunctionKind.Payload))]
        };
        using var game = Episode.Load(Scenario.Write(catalog.ForScenario(plan)),Scenario.Write(plan));
        game.Bind("Штаб",new Fixed(t => t switch
        {
            0 => [new() { OperatorOrder = valid }],
            2 => [new() { OperatorOrder = valid with { Id = "ошибка-прибора",Priority = 100,
                Program = valid.Program! with { Part = "несуществующий" } } }],
            4 => [new() { OperatorOrder = valid with { Id = "ошибка-нагрузки",Priority = 101,
                Program = valid.Program! with { Load = "несуществующая" } } }],
            6 => [new() { OperatorOrder = valid with { Id = "запрет",Priority = 102,
                Program = valid.Program! with { Fire = FireSelection.Forbidden,Part = "несуществующий" } } }],
            _ => []
        }));
        game.Advance(6);
        var accepted = game.View("Оператор").OperatorOrders;
        Check.That(accepted.Any(o => o.Order.Id == "огонь" && o.Stage == OperatorOrderStage.Running) &&
            accepted.Count(o => o.Stage == OperatorOrderStage.Rejected) == 2,
            "A higher-priority FireMode with an unknown device or load is rejected before replacing the valid active fire mode.");
        game.Advance(4);
        Check.That(game.View("Оператор").OperatorOrders.Any(o => o.Order.Id == "запрет" && o.Stage == OperatorOrderStage.Running),
            "Explicit prohibition replaces the active mode without requiring a working payload selector.");
    }

    private static void Adapter(Func<Fixed,Episode> start)
    {
        using var game = start(new(_ => []));
        var staged = new List<ActorAction>();
        var tools = new TerraProgramTools();
        var context = new TerraToolContext(game,"Штаб",game.View("Штаб"),false,staged);
        foreach (string bad in new[]
        {
            """{"recipient":"Оператор","id":"ошибка","revision":1,"program":{"vehicle":"Машина","destination":{"x":0,"y":0}}}""",
            """{"recipient":"Оператор","id":"ошибка","revision":1,"program":{"kind":"Move","vehicle":"Машина","destination":{"x":0}}}""",
            """{"recipient":"Оператор","id":"ошибка","revision":1,"program":{"kind":"Move","vehicle":"Машина","destination":{"x":0,"y":0},"unexpected":true}}"""
        })
        {
            using var json = System.Text.Json.JsonDocument.Parse(bad);
            var reply = System.Text.Json.JsonSerializer.SerializeToElement(tools.Invoke(context,"issue",json.RootElement),TerraToolJson.Options);
            Check.That(!reply.GetProperty("ok").GetBoolean() && staged.Count == 0,
                "Missing enum/point constructor fields and unknown parameters return repairable errors without staging an unintended default program.");
        }
        using var valid = System.Text.Json.JsonDocument.Parse(
            """{"recipient":"Оператор","id":"ноль","revision":1,"program":{"kind":"Move","vehicle":"Машина","destination":{"x":0,"y":0}}}""");
        var good = System.Text.Json.JsonSerializer.SerializeToElement(tools.Invoke(context,"issue",valid.RootElement),TerraToolJson.Options);
        Check.That(good.GetProperty("ok").GetBoolean() && staged.Count == 1 &&
            staged[0].OperatorOrder!.Program!.Destination == new Point(0,0) && game.View("Оператор").OperatorOrders.IsEmpty,
            "Explicit zero coordinates are valid; a staged tool call itself neither sends nor applies an order.");
    }

    private static void LateDecision(Func<Fixed,Episode> start,OperatorOrder first)
    {
        using var game = start(new(t => t switch
        {
            0 => [new() { OperatorOrder = first }],
            4 => [new() { OperatorOrder = new("Оператор",first.Id,2,Operation:OperatorOrderOperation.Cancel) }],
            _ => []
        }));
        game.Advance(4);
        var call = new ProgramCall(new(Guid.NewGuid(),999,"Оператор",1),game.View("Оператор"),"{}");
        var pending = new ReferenceProgram().DecideAsync(call,CancellationToken.None).GetAwaiter().GetResult();
        Check.That(pending.Actions.Any(a => a.Command != null && a.OperatorExecution is { Revision: 1 }),
            "Every typed function request carries the operator order and revision that produced it.");
        game.Advance(4);
        int before = game.Events.Count(e => e.Source == "Оператор" && e.Request != null);
        typeof(Episode).GetMethod("Apply",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .Invoke(game,[new DecisionResult[] { new(call,pending) }]);
        Check.That(game.Events.Count(e => e.Source == "Оператор" && e.Request != null) == before &&
            game.EventsFor("Оператор").Any(e => e.Kind == "action-refused" && e.Detail.Contains("отменено до выдачи")),
            "A frozen old decision cannot issue a new machine command after cancellation reached its operator; an already accepted controller route is not silently revoked.");
    }
}
