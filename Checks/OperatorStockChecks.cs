namespace Nrtk;

static class OperatorStockChecks
{
    const string Head = "HQ",Worker = "Оператор",Other = "Другой",Admin = "Права",Lieutenant = "Lt",Warehouse = "Склад";
    const string Vehicle = "Атлас",Reserve = "Пополнение",Kit = "Комплект",Repair = "Ремонт";
    static readonly ProgramSpec Spec = new("operator-stock-check","1",External:true,InitialMemory:"{}");
    static readonly StockOrder Service = new("S17",Warehouse,Kit,Vehicle) { WorkId = Repair };
    static readonly StockOrder Supply = new("S18",Warehouse,Reserve,Reserve);
    static readonly PermissionKey StockRight = new(Head,PermissionKind.IssueStock,Warehouse,Scope:"запас");

    sealed class Script(bool revoke = false,bool reparent = false) : IActorProgram
    {
        readonly ReferenceProgram reference = new();
        public async ValueTask<ProgramReply> DecideAsync(ProgramCall call,CancellationToken token)
        {
            long at = call.Input.NowUs/1_000_000;
            if (call.Input.Actor == Worker)
            {
                var reply = await reference.DecideAsync(call,token);
                return at != 4 ? reply : reply with { Actions = [.. reply.Actions,
                    new() { Stock = Service with { Quantity = 2 },OperatorExecution = new("P17",1) }] };
            }
            ActorAction[] actions = (call.Input.Actor,at) switch
            {
                (Head,0) => [new() { OperatorOrder = new(Worker,"P17",1,new(OperatorProgramKind.Service,Vehicle) { Stock = Service }) },
                    new() { OperatorOrder = new(Worker,"P18",1,new(OperatorProgramKind.Supply,Vehicle) { Stock = Supply }) }],
                (Head,2) when reparent => [new() { Reparent = new(Worker,1,Lieutenant) }],
                (Head,12) when !reparent => [new() { OperatorOrder = new(Worker,"P17-changed",1,
                    new(OperatorProgramKind.Service,Vehicle) { Stock = Service with { Quantity = 2 } }) }],
                (Admin,2) when revoke => [new() { PermissionChange = new(StockRight,1,false) }],
                (Other,4) => [new() { Stock = Service,OperatorExecution = new("P17",1) },new() { Stock = Supply }],
                _ => []
            };
            return new(actions,"Фиксированная проверка узкой складской доверенности",call.Memory);
        }
    }

    static Scenario Setup(Scenario basis,bool lieutenant)
    {
        var worker = basis.Actors[0] with { Actor = Worker,Role = ActorRole.Operator,CanDrive = false,CanUsePayload = false,
            Local = false,TypedOrdersOnly = true,Program = Spec,Charter = "",Feeds = [new(Vehicle)] };
        var head = new ActorProfile(worker.Side,Head,"",default,false,false,10_000_000,false)
            { Role = ActorRole.Commander,Program = Spec,Feeds = [new(Vehicle)] };
        var extra = head with { Actor = Other,Role = ActorRole.Operator,Feeds = [] };
        var admin = extra with { Actor = Admin };
        var plan = basis with
        {
            CommandModel = true,Mode = DecisionMode.Comparison,DurationUs = 20_000_000,Deliveries = [],
            Mail = new(MessageBytes:64,LifetimeUs:20_000_000,MaxPending:128),
            Actors = [worker,basis.Actors[1] with { Local = true,TypedOrdersOnly = true,CanDrive = false,CanUsePayload = false },head,extra,admin],
            Vehicles = [basis.Vehicles[0] with { Conditions = [new("camera",0)] },basis.Vehicles[1],
                basis.Vehicles[0] with { Vehicle = Reserve,Side = worker.Side,Start = new(new(32,85),0),Conditions = [] }],
            Goals = [basis.Goals[0] with { Vehicles = [Vehicle] },basis.Goals[1]],
            People = [new("Мастер",worker.Side,false,true,0,0)],
            WorkSites = [new("Пост",worker.Side,1)],
            WorkOrders = [new(Repair,"Пост",Vehicle,"camera",WorkKind.Repair,2_000_000,Kit)],
            Boards = [new(worker.Side,Warehouse,[],[])],
            Stock = [new(Kit,Warehouse,"запас",StockKind.Consumable),new(Reserve,Warehouse,"запас",StockKind.Equipment)],
            SupplyRoutes = [new(Warehouse,Vehicle,true,1,1_000_000,2_000_000),new(Warehouse,Reserve,true,1,1_000_000,2_000_000)],
            Permissions = [],PermissionAdmins = [new(Admin,StockRight)],
            Terminals = [new("hq","","",100_000,Addresses:[Head,Warehouse,Admin,Other],Station:new(new(30,80,1),worker.Side,new())),
                new("operator","","",100_000,Addresses:[Worker],Station:new(new(35,80,1),worker.Side,new()))],
            Resources = [new("out",100_000),new("back",100_000)],
            Links = [new("out","hq","operator",["out"],100_000,500_000),new("back","operator","hq",["back"],100_000,500_000)]
        };
        var lt = head with { Actor = Lieutenant,Role = ActorRole.Leader,Superior = Head,InitialInfo = "Прими оператора без расходования резерва." };
        return CommandPreparation.Organize(plan,Head,lieutenant ? [new(lt,[],[],[])] : []);
    }

    static void Bind(Episode game,Script program)
    {
        foreach (var actor in game.Scenario.Actors.Where(a => a.Program == Spec)) game.Bind(actor.Actor,program);
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Scenario",file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Read("catalog.json");
        foreach (bool reparent in new[] { false,true })
        {
            var script = new Script(reparent:reparent);
            using var game = Episode.Load(catalog,Scenario.Write(Setup(basis,reparent)));
            Bind(game,script);
            string serial = game.PartState(Vehicle,"camera").Serial;
            Check.That(!game.Machines.Any(m => m.Vehicle == Reserve) &&
                !game.Permissions.Any(p => p.Allowed && p.Key.Actor == Worker && p.Key.Kind == PermissionKind.IssueStock),
                "An operator has no general warehouse grant; reserve equipment is physically absent before issue.");
            game.Advance(6);
            Check.That(game.Inventory.Requests.Length == 2 && game.Inventory.Requests.All(r => r.Author == Worker &&
                r.Order.CommandOwner == Head && r.OperatorAuthority?.Commander == Head),
                "Both vetted programmes traverse the actual operator's link and warehouse admission using the commander's narrow authority.");
            using var resumed = Episode.Resume(game.Snapshot());
            Bind(resumed,script);
            game.Advance(12);
            resumed.Advance(12);
            foreach (var run in new[] { game,resumed })
            {
                var own = run.View(Worker);
                Check.That(run.Machines.Any(m => m.Vehicle == Reserve) && run.Jobs.Single().Stage == WorkStage.Completed &&
                    run.PartState(Vehicle,"camera").Durability > 0 && run.PartState(Vehicle,"camera").Serial == serial &&
                    run.Inventory.Requests is [{ Stage: StockStage.Used },{ Stage: StockStage.Ready }],
                    "Supply deploys real equipment after transport; Service consumes one real kit and repairs the existing part.");
                Check.That(own.Stock.Balances.IsEmpty && own.Stock.Destinations.IsEmpty && own.Stock.Requests.Length == 2 &&
                    own.OperatorOrders.Count(o => o.Stage == OperatorOrderStage.Completed) == 2 &&
                    run.View(Head).OperatorReports.Count(r => r.Stage == OperatorOrderStage.Completed) == 2 &&
                    run.EventsFor(Other).Any(e => e.Kind == "action-refused") && run.EventsFor(Worker).Any(e => e.Kind == "action-refused"),
                    "Only request-scoped real statuses reach the operator; forged foreign authority and modified quantities create no extra issue.");
                Check.That(!reparent || run.CommandParent(Worker) == Lieutenant,
                    "A genuinely accepted programme survives later reparenting; no late command-authority revocation cancels it implicitly.");
                Check.That(reparent || own.OperatorOrders.Any(o => o.Order.Id == "P17-changed" && o.Stage == OperatorOrderStage.Impossible),
                    "A new programme with changed content under an old stock key cannot reuse its earlier successful result.");
            }
            Check.That(game.Inventory == resumed.Inventory && game.Jobs.SequenceEqual(resumed.Jobs),
                "Restoring in-transit/service operations neither reserves resources twice nor repeats repair.");
        }
        using var denied = Episode.Load(catalog,Scenario.Write(Setup(basis,false)));
        Bind(denied,new(revoke:true));
        denied.Advance(10);
        Check.That(denied.Inventory.Requests.IsEmpty && !denied.Machines.Any(m => m.Vehicle == Reserve) &&
            denied.PartState(Vehicle,"camera").Durability == 0 &&
            denied.EventsFor(Worker).Any(e => e.Kind == "stock-reply" && e.Detail.Contains("Нет права")) &&
            denied.View(Worker).OperatorOrders.Count(o => o.Stage == OperatorOrderStage.Impossible) == 2,
            "Revoked warehouse authority is checked after real delivery, before reservation or any physical effect.");
    }
}
