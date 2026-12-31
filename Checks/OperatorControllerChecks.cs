namespace Nrtk;

static class OperatorControllerChecks
{
    const string Head = "Штаб",Worker = "Оператор",Vehicle = "Машина";
    sealed class Orders(string sensor) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call,CancellationToken token)
        {
            ActorAction[] orders = (call.Input.NowUs/1_000_000) switch
            {
                0 => [new() { OperatorOrder = new(Worker,"старый",1,new(OperatorProgramKind.Move,Vehicle)
                    { Destination = new(110,80) }) },new() { OperatorOrder = new(Worker,"датчик",1,
                    new(OperatorProgramKind.Configure,Vehicle) { Part = sensor,Enabled = false }) }],
                2 => [new() { OperatorOrder = new(Worker,"новый",1,new(OperatorProgramKind.Move,Vehicle)
                    { Destination = new(60,80) },Priority:1) }],
                _ => []
            };
            return ValueTask.FromResult(new ProgramReply(orders,"Фиксированная замена по двум реальным маршрутам"));
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Scenario",file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var build = catalog.Get("Гранит",1);
        string radio = build.Design.Owner(FunctionKind.Radio)!.Id;
        string sensor = build.SensorPart(build.Sensors[0])!;
        var worker = basis.Actors[0] with { Actor = Worker,Vehicle = Vehicle,Local = false,CanUsePayload = false,
            TypedOrdersOnly = true,Superior = Head,Feeds = [new(Vehicle)],Addresses = [new(Head)] };
        var head = new ActorProfile(worker.Side,Head,"",default,false,false,10_000_000,false)
            { Role = ActorRole.Commander,Program = new("reorder-fixed","1",External:true),Feeds = [new(Vehicle)],Addresses = [new(Worker)] };
        var enemy = basis.Actors[1] with { Local = true,CanDrive = false,CanUsePayload = false,TypedOrdersOnly = true };
        var plan = basis with
        {
            Map = Terrain.City,Mode = DecisionMode.Comparison,DurationUs = 25_000_000,CommandLifetimeUs = 20_000_000,
            Actors = [head,worker,enemy],Vehicles = [basis.Vehicles[0] with { Vehicle = Vehicle,Start = new(new(20,80),0) },basis.Vehicles[1]],
            Mail = new(MessageBytes:64,LifetimeUs:20_000_000,MaxPending:64),
            Functions = [new(Vehicle,FunctionKind.Camera,Worker)],
            Permissions = [new(new(Worker,PermissionKind.Candidate,Vehicle,FunctionKind.Camera))],
            Terminals = [new("Деск","","",8192,Addresses:[Head,Worker],Station:new(new(20,100,1),worker.Side,new())),
                new("Борт",Vehicle,radio,8192,Addresses:[Vehicle]),new("Враг",enemy.Vehicle,radio,8192,Addresses:[enemy.Vehicle,enemy.Actor])],
            Resources = [new("slow",512),new("fast",512),new("back",512)],
            Links = [new("медленный","Деск","Борт",["slow"],512,6_000_000),
                new("быстрый","Деск","Борт",["fast"],512,0),new("обратно","Борт","Деск",["back"],512,0)],
            Outages = [new("быстрый",0,3_000_000)]
        };
        var script = new Orders(sensor);
        using var game = Episode.Load(Scenario.Write(catalog),Scenario.Write(plan));
        game.Bind(Head,script);
        game.Advance(7);
        Check.That(game.Machines.Single(m => m.Vehicle == Vehicle).Guidance == new Point(60,80),
            "The newer request first arrives on the recovered fast route and is actually admitted by the controller.");
        string snapshot = game.Snapshot();
        using var resumed = Episode.Resume(snapshot);
        resumed.Bind(Head,script);
        game.Advance(4);
        resumed.Advance(4);
        foreach (var run in new[] { game,resumed })
        {
            var issued = run.Events.Where(e => e.Request?.OperatorExecution?.Id == "старый").Select(e => e.Request!).Single();
            Check.That(run.Machines.Single(m => m.Vehicle == Vehicle).Guidance == new Point(60,80) &&
                run.Events.Any(e => e.Kind == "refused" && e.CommandId == issued.Id && e.Detail.Contains("более поздней")) &&
                !run.Events.Any(e => e.Kind == "accepted" && e.CommandId == issued.Id),
                "An older first arrival on the slow route cannot overwrite the newer accepted command, including after restoring before its arrival.");
            Check.That(run.View(Worker).OperatorOrders.Any(o => o.Order.Id == "новый" && o.Stage == OperatorOrderStage.Running &&
                !o.Reason.Contains("отклонил")),
                "A delayed refusal for the old programme is not attributed to the newer programme using the same function.");
            Check.That(run.View(Worker).Self!.Devices.Any(d => d.Part == sensor && !d.Enabled),
                "A lower issuance counter for another physical function remains independent of movement ordering.");
        }
        Check.That(game.Machines.Single(m => m.Vehicle == Vehicle) == resumed.Machines.Single(m => m.Vehicle == Vehicle),
            "Actual world motion and controller ordering continue identically after a checkpoint.");
    }
}
