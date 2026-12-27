namespace Nrtk;

static class TaskDeliveryChecks
{
    private sealed class Orders(PermissionKey key, bool amendments = false) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            string to = key.Endpoint;
            if (amendments && call.Input.Actor == key.Actor && call.Id.Cycle == 1)
                return new(new ProgramReply([
                    new() { Task = new(to, "A", "Осмотреть склон", TaskOperation.Amend, new(30, 70)) },
                    new() { Task = new(to, "A", "Осмотреть мост", TaskOperation.Amend, new(40, 80)) }
                ], "Уточнение маршрута"));
            ActorAction? action = (call.Input.Actor == key.Actor, call.Input.NowUs / 1_000_000) switch
            {
                (true, 0) => new() { Task = new(to, "A", Operation: TaskOperation.Cancel) },
                (true, 4) => new() { Task = new(to, "C", "Осмотреть") },
                (true, 8) => new() { Task = new(to, "C", "Доложить", TaskOperation.Amend) },
                (true, 12) => new() { Task = new(to, "B", Operation: TaskOperation.Cancel) },
                (true, 16) => new() { Task = new(to, "D", "Вернуться") },
                (false, 7 or 12) => new() { Task = new(to, "C", Operation: TaskOperation.Complete) },
                (false, 17) => new() { PermissionChange = new(key, 1, false) },
                _ => null
            };
            return new(new ProgramReply(action == null ? [] : [action], "Проверка поручения", call.Memory));
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var source = Scenario.Read<Scenario>(Read("pass.json"));
        const string sender = "Старший";
        var worker = source.Actors[0] with
        {
            Superior = sender, CanDrive = false, CanUsePayload = false, Program = new("orders", "1", External: true),
            InitialTasks = [new("A", "Осмотреть", Author: sender), new("B", "Доложить")],
            Directive = new("Один раз", "A")
        };
        string name = worker.Actor;
        var leader = new ActorProfile(worker.Side, sender, "", default, false, false, 1, false)
            { Role = ActorRole.Leader, Program = worker.Program, Addresses = [new(name)] };
        var key = new PermissionKey(sender, PermissionKind.AssignTask, name);
        TerminalProfile Desk(string actor, int x) => new(actor, "", "", 8192, Addresses: [actor],
            Station: new(new(x, 80, 1), worker.Side, new()));
        var setup = source with
        {
            Actors = [worker, source.Actors[1], leader], PermissionAdmins = [new(name, key)],
            Terminals = [Desk(sender, 30), Desk(name, 35)],
            Resources = [new("send", 512), new("back", 512)],
            Links = [new("task", sender, name, ["send"], 512, 500_000),
                new("ack", name, sender, ["back"], 512, 500_000)],
            Outages = [new("ack", 16_000_000, 30_000_000)]
        };
        var orders = new Orders(key);
        void Bind(Episode battle)
        {
            battle.Bind(sender, orders);
            battle.Bind(name, orders);
        }

        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(setup));
        Bind(battle);
        battle.Advance(3);
        Check.That(battle.View(name).Brief.Directive?.TaskId == "A",
            "An in-flight cancellation must leave the original instruction intact.");
        using var replaced = Episode.Resume(battle.Snapshot());
        Bind(replaced);
        replaced.SetDirective(name, new("Позднее", "B"));
        replaced.Advance(1);
        battle.Advance(1);
        using var resumed = Episode.Resume(battle.Snapshot());
        Check.That(replaced.View(name).Brief is { Directive.TaskId: "B", Tasks: [{ State: TaskState.Cancelled }, _] } &&
            resumed.View(name).Brief is { Directive: null, Tasks: [{ State: TaskState.Cancelled }, _] },
            "Delivery only clears the matching active instruction, including across saves.");
        battle.Advance(4);
        var received = battle.View(name);
        Check.That(received.Brief.Tasks[^1] is { Id: "C", State: TaskState.Active, ChangedUs: 7_500_000 } &&
            received.Controls.All(c => c.Actor != name),
            "A new task grants no function. A guessed ID cannot complete work absent from the issued input.");
        battle.SetDirective(name, new("После проверки", "C"));
        battle.Advance(4);
        Check.That(battle.View(name).Brief.Tasks[^1] is { Text: "Доложить", Revision: 2 } &&
            battle.View(name).Brief.Directive?.TaskId == "C" && received.Brief.Tasks[^1].Text == "Осмотреть",
            "A delivered amendment keeps the binding without rewriting prior inputs.");
        battle.Advance(8);
        var final = battle.View(name);
        var receipts = battle.EventsFor(name).Where(e => e.Kind == "task").ToArray();
        Check.That(final.Brief is { Directive: null, Tasks: [_, { State: TaskState.Active }, { State: TaskState.Completed }] } &&
            receipts.Any(e => e.TimeUs == 15_500_000 && e.Detail.Contains("чужую задачу")) &&
            receipts.Any(e => e.TimeUs == 19_500_000 && e.Detail.Contains("Нет права ставить задачи")) &&
            final.Permissions.Any(p => p.Key == key && !p.Allowed) &&
            battle.View(sender).Permissions.Any(p => p.Key == key && p.Allowed),
            "Completion clears the bound instruction. Foreign cancellation and an order revoked in transit fail locally.");

        using var fast = Episode.Load(Read("catalog.json"), Scenario.Write(setup with { Mail = new(MessageBytes: 64) }));
        fast.Bind(name, orders);
        fast.Bind(sender, new Orders(key, amendments: true));
        fast.Advance(1);
        using var inflight = Episode.Resume(fast.Snapshot());
        Bind(inflight);
        inflight.Advance(1);
        using var saved = Episode.Resume(inflight.Snapshot());
        var deliveries = saved.EventsFor(name).Where(e => e.Task != null).ToArray();
        var requests = saved.Events.Where(e => e.Kind == "task-request").ToArray();
        var decision = saved.Events.Single(e => e.Source == sender && e.Decision?.Cycle == 1);
        Check.That(requests.Length == 2 && decision.Order < requests[0].Order &&
            deliveries is [{ TimeUs: 1_625_000 }, { TimeUs: 1_750_000 }] &&
            deliveries.Select(e => e.Task).SequenceEqual(decision.Decision!.Reply!.Actions.Select(a => a.Task)) &&
            saved.View(name).Brief.Tasks[0] is { Revision: 3, Text: "Осмотреть мост", Destination: { X: 40, Y: 80 } } &&
            !saved.EventsFor(sender).Any(e => e.Task != null || e.Kind == "task") &&
            !saved.EventsFor(source.Actors[1].Actor).Any(e => e.Task != null),
            "The recipient keeps both amendments, including the destination superseded before the next decision.");
        for (int i = 0; i < requests.Length; i++)
        {
            long id = requests[i].CommandId!.Value;
            var arrival = saved.Events.Single(e => e.CommandId == id && e.Kind == "task-received");
            Check.That(requests[i].Order < arrival.Order && arrival.Task == deliveries[i].Task &&
                arrival.Order < saved.Events.Single(e => e.CommandId == id && e.Kind == "task").Order &&
                id > uint.MaxValue && deliveries[i].CommandId == Message.Number(id),
                "Each receipt precedes admission and exposes only the sender-local number to the recipient.");
        }
    }
}
