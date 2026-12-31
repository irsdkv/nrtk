namespace Nrtk;

// Fixed permitted inputs test programme choices; actual network/world acceptance has a separate fixture.
static class OperatorFlagProgramChecks
{
    static ProgramReply Decide(ActorView view,string memory = "{}") => new ReferenceProgram()
        .DecideAsync(new(new(Guid.NewGuid(),1,view.Actor,1),view,memory),CancellationToken.None).GetAwaiter().GetResult();
    static OperatorOrderRecord Record(ActorView view,OperatorProgram program) => new("HQ",
        new(view.Actor,"flag",1,program),1,view.NowUs,OperatorOrderStage.Running,view.NowUs,"Начато",1);
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Scenario",file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var plan = basis with
        {
            Map = Terrain.City,Mode = DecisionMode.Comparison,CommandModel = true,
            Contest = new(BattleKind.Flag),EndWhen = basis.Actors[0].Side,
            Goals = [basis.Goals[0] with { Center = new(25,80),RadiusM = 1,Function = FunctionKind.Drive },
                basis.Goals[1] with { Center = new(120,80),RadiusM = 1,Function = FunctionKind.Drive }],
            Vehicles = [basis.Vehicles[0] with { Start = new(new(40,80),0) },basis.Vehicles[1]],
            Actors = [.. basis.Actors.Select(a => a with { Local = true,TypedOrdersOnly = true,CanUsePayload = false })]
        };
        using var game = Episode.Load(Read("catalog.json"),Scenario.Write(plan));
        game.Advance(2);
        var original = game.View(plan.Actors[0].Actor);
        var here = new Point(40,80);
        long now = 2_000_000;
        var self = original.Self! with { SampleUs = now,Pose = new(here,0),NavigationUs = now,NavigationAvailable = true,CarryingFlag = false };
        var view = original with { NowUs = now,Self = self,SelfReceivedUs = now };
        var approach = new Point(40,90);
        var end = new Point(50,90);
        var target = new Point(70,80);
        var program = new OperatorProgram(OperatorProgramKind.EscortFlag,self.Vehicle)
            { TargetVehicle = "Носитель",Route = [approach,end],RadiusM = .5 };
        var fix = new OperatorEscortFix("Носитель",1,now,target,1,now,true,
            [new("Носитель-оператор",now),new("HQ",now),new(view.Actor,now)]);
        view = view with { OperatorOrders = [Record(view,program)],OperatorEscorts = [new(view.Actor,"flag",1,fix)] };
        var first = Decide(view);
        Check.That(first.Actions.Any(a => a.Command is { Function: FunctionKind.Drive } move &&
            move.Target.Y > here.Y && move.Target != target),"Escort obeys the first approach waypoint instead of immediately following the carrier.");
        var second = Decide(view with { Self = self with { Pose = new(approach,0) } },first.Memory!);
        Check.That(second.Actions.Any(a => a.Command?.Target == end),"Ordered approach progress survives programme memory.");
        var follow = Decide(view with { Self = self with { Pose = new(end,0) } },second.Memory!);
        Check.That(follow.Actions.Any(a => a.Command is { Ground: null } move && move.Target != end),
            "After the approach escort follows only its delivered carrier position.");
        foreach (var bad in new OperatorEscortFix?[] { null,fix with { Carrying = false },
            fix with { SampleUs = 0,PositionUs = 0 },fix with { SampleUs = 6_000_000,PositionUs = null },fix with { SampleUs = 6_000_000,PositionUs = 0 } })
        {
            var input = view with { NowUs = 6_000_000,Self = self with { SampleUs = 6_000_000,NavigationUs = 6_000_000 },
                SelfReceivedUs = 6_000_000,OperatorEscorts = bad == null ? [] : [new(view.Actor,"flag",1,bad)] };
            var blocked = Decide(input,second.Memory!);
            Check.That(blocked.Actions.Any(a => a.Command?.Ground == GroundOrder.Stop) &&
                !blocked.Actions.Any(a => a.Command is { Ground: null }),
                "Unknown, lost, stale or unnavigable carrier evidence requests Stop without following hidden position.");
        }
        var missing = view with { OperatorEscorts = [] };
        var waiting = Decide(missing);
        var waitStatus = waiting.Actions.Single(a => a.OperatorProgress != null).OperatorProgress!;
        var stable = missing with { OperatorOrders = [missing.OperatorOrders[0] with { Stage = waitStatus.Stage,Reason = waitStatus.Reason }] };
        var unchanged = Decide(stable,waiting.Memory!);
        Check.That(!unchanged.Actions.Any(a => a.OperatorProgress != null),
            "Unchanged missing evidence never alternates generic and stale Running statuses.");
        var confirmed = stable with { NowUs = 3_000_000,SelfReceivedUs = 3_000_000,
            Self = self with { SampleUs = 3_000_000,Ground = GroundOrder.Stop,Pose = new(new(40.1,80.1),0) } };
        Check.That(!Decide(confirmed,waiting.Memory!).Actions.Any(a => a.Command != null),
            "Fresh actual Stop ignores irrelevant navigation jitter without issuing another command.");
        var unconfirmed = Decide(stable with { NowUs = 6_000_000 },waiting.Memory!);
        Check.That(unconfirmed.Actions.Any(a => a.Command?.Ground == GroundOrder.Stop),
            "Unknown delivery does not suppress Stop forever: it retries after the existing freshness interval.");
        var moving = confirmed with { Self = confirmed.Self! with { Ground = GroundOrder.Go,
            LastResult = new(100,true,"Принята старая команда движения",3_000_000),LastResultFunction = FunctionKind.Drive } };
        Check.That(Decide(moving,waiting.Memory!).Actions.Any(a => a.Command?.Ground == GroundOrder.Stop),
            "A newer accepted conflicting movement causes a new Stop request even before the retry interval.");
        var refusedInput = stable with { NowUs = 3_000_000,SelfReceivedUs = 3_000_000,
            Self = self with { SampleUs = 3_000_000,LastResult = new(101,false,"Команда вне срока действия",3_000_000),
                LastResultFunction = FunctionKind.Drive,LastResultOperatorExecution = new("flag",1,1),LastResultExpired = true } };
        var refused = Decide(refusedInput,waiting.Memory!);
        var retryInput = refusedInput with { NowUs = 6_000_000,SelfReceivedUs = 6_000_000,
            Self = refusedInput.Self! with { SampleUs = 6_000_000 } };
        var retried = Decide(retryInput,refused.Memory!);
        Check.That(retried.Actions.Any(a => a.Command?.Ground == GroundOrder.Stop),
            "A proven expired Stop leaves the unchanged-readiness block and retries under Wait.");
        var late = retryInput with { NowUs = 7_000_000,SelfReceivedUs = 7_000_000,
            Self = retryInput.Self! with { SampleUs = 7_000_000,Ground = GroundOrder.Stop,
                LastResult = new(101,false,"Команда вне срока действия",7_000_000) } };
        Check.That(!Decide(late,retried.Memory!).Actions.Any(a => a.OperatorProgress?.Reason.Contains("Контроллер отклонил") == true),
            "A delayed expiry from an earlier issuance is not attributed to the newer attempt.");
        var recovered = Decide(view with { OperatorOrders = stable.OperatorOrders },unchanged.Memory!);
        Check.That(recovered.Actions.Count(a => a.OperatorProgress != null) == 1 && recovered.Actions.Any(a => a.Command?.Ground == null && a.Command != null),
            "Fresh evidence reports one recovery and resumes the explicit approach.");
        var blind = Decide(view with { NowUs = 6_000_000 },first.Memory!);
        Check.That(blind.Actions.Any(a => a.Command?.Ground == GroundOrder.Stop),
            "When both own telemetry and carrier data expire, an authorized escort still requests a stop; actual delivery remains separate.");
        var noPose = Decide(view with { Self = self with { NavigationAvailable = false } },first.Memory!);
        Check.That(noPose.Actions.Any(a => a.Command?.Ground == GroundOrder.Stop),"Losing own navigation does not suppress a legal stop request.");
        var deliver = new OperatorProgram(OperatorProgramKind.DeliverFlag,self.Vehicle)
            { Route = [target],ReturnRoute = [new(25,80)],RadiusM = .5 };
        var pickup = Decide(view with { Self = self with { CarryingFlag = true },OperatorOrders = [Record(view,deliver)],OperatorEscorts = [] });
        Check.That(pickup.Actions.Any(a => a.OperatorProgress?.Reason.Contains("подбор") == true) &&
            pickup.Actions.Any(a => a.Command is { } move && move.Target.X < here.X),
            "Own confirmed pickup selects explicit ReturnRoute and reports that transition.");
        var unknown = Decide(view with { OperatorOrders = [Record(view,deliver)],OperatorEscorts = [] });
        Check.That(!unknown.Actions.Any(a => a.OperatorProgress?.Reason.Contains("подбор") == true),
            "Public carried phase alone never selects this vehicle's return route.");
    }
}
