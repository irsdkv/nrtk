namespace Nrtk;

static class OperatorExpiryChecks
{
    const string Head = "Штаб",Worker = "Оператор",Vehicle = "Машина";
    sealed class Orders(OperatorProgram program) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call,CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply(call.Input.NowUs == 0 ?
                [new() { OperatorOrder = new(Worker,"expiry",1,program) }] : [],"Проверка явного отказа по сроку"));
    }
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Scenario",file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var build = catalog.Get("Гранит",1);
        string radio = build.Design.Owner(FunctionKind.Radio)!.Id;
        var worker = basis.Actors[0] with { Actor = Worker,Vehicle = Vehicle,Local = false,TypedOrdersOnly = true,
            Superior = Head,Feeds = [new(Vehicle)],Addresses = [new(Head)] };
        var head = new ActorProfile(worker.Side,Head,"",default,false,false,10_000_000,false)
            { Role = ActorRole.Commander,Program = new("expiry-fixed","1",External:true),Feeds = [new(Vehicle)],Addresses = [new(Worker)] };
        var enemy = basis.Actors[1] with { Local = true,CanDrive = false,CanUsePayload = false,TypedOrdersOnly = true };
        var plan = basis with
        {
            Map = Terrain.City,Mode = DecisionMode.Comparison,DurationUs = 40_000_000,CommandLifetimeUs = 5_000_000,
            Actors = [head,worker,enemy],Vehicles = [basis.Vehicles[0] with { Vehicle = Vehicle,Start = new(new(20,80),0) },basis.Vehicles[1]],
            Mail = new(MessageBytes:64,LifetimeUs:20_000_000,MaxPending:64),
            Terminals = [new("Деск","","",8192,Addresses:[Head,Worker],Station:new(new(20,100,1),worker.Side,new())),
                new("Борт",Vehicle,radio,8192,Addresses:[Vehicle]),new("Враг",enemy.Vehicle,radio,8192,Addresses:[enemy.Vehicle,enemy.Actor])],
            Resources = [new("slow",512),new("fast",512),new("back",512)],
            Links = [new("медленный","Деск","Борт",["slow"],512,6_000_000),
                new("быстрый","Деск","Борт",["fast"],512,0),new("обратно","Борт","Деск",["back"],512,0)],
            Outages = [new("быстрый",0,10_000_000)]
        };
        foreach (var (kind,reaction) in new[] { (OperatorProgramKind.HoldArea,ProgramFailureReaction.Wait),
            (OperatorProgramKind.HoldArea,ProgramFailureReaction.Fail),(OperatorProgramKind.UsePayload,ProgramFailureReaction.Wait) })
        {
            var option = build.PayloadOptions()[0];
            var program = new OperatorProgram(kind,Vehicle) { Destination = new(60,80),RadiusM = .5,
                Part = kind == OperatorProgramKind.UsePayload ? option.Part : null,
                Load = kind == OperatorProgramKind.UsePayload ? option.Effect.Load.Name : null,
                Reactions = new(Failure:reaction) };
            var script = new Orders(program);
            using var game = Episode.Load(Scenario.Write(catalog),Scenario.Write(plan));
            game.Bind(Head,script);
            int charges = game.Machines.Single(m => m.Vehicle == Vehicle).Charges;
            game.Advance(10);
            Check.That(game.Events.Any(e => e.Kind == "refused" && e.Detail.Contains("вне срока")) &&
                game.View(Worker).Self is { LastResultExpired: true,LastResultOperatorExecution: { Attempt: 1 } },
                "The first ordinary controller packet actually arrives after expiry; exact received result proves it was not applied.");
            using var resumed = Episode.Resume(game.Snapshot());
            resumed.Bind(Head,script);
            game.Advance(20);
            resumed.Advance(20);
            foreach (var run in new[] { game,resumed })
            {
                var requests = run.Events.Where(e => e.Request?.OperatorExecution?.Id == "expiry" && e.Request.Ground == null)
                    .Select(e => e.Request!).ToArray();
                if (reaction == ProgramFailureReaction.Fail)
                    Check.That(requests.Length == 1 && run.Machines.Single(m => m.Vehicle == Vehicle).Pose.Position == new Point(20,80) &&
                        run.View(Worker).OperatorOrders.Any(o => o.Stage == OperatorOrderStage.Impossible),
                        "Explicit Fail is terminal and never retries a proven expired command.");
                else
                    Check.That(requests.Length == 2 && run.Events.Any(e => e.Kind == "accepted" && e.CommandId == requests[1].Id) &&
                        (kind == OperatorProgramKind.UsePayload ? run.Machines.Single(m => m.Vehicle == Vehicle).Charges == charges-1 :
                            run.Machines.Single(m => m.Vehicle == Vehicle).Pose.Position.X > 20),
                        "Wait retries only the explicitly expired unapplied attempt through ordinary transport; movement works or one discrete charge is used.");
            }
            Check.That(game.Machines.Single(m => m.Vehicle == Vehicle) == resumed.Machines.Single(m => m.Vehicle == Vehicle),
                "Restoring after the confirmed expiry preserves retry state and physical effects.");
        }
    }
}
