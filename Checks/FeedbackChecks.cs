using System.Text.Json;

namespace Nrtk;

static class FeedbackChecks
{
    private sealed class Sender : IActorProgram
    {
        public readonly List<ActorView> Inputs = [];

        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Inputs.Add(call.Input);
            return new(new ProgramReply(call.Id.Cycle == 1 ?
            [
                new() { Handover = new("Атлас", FunctionKind.Drive, 1) },
                new() { Send = new("Неизвестный адрес", "Проверка") },
                new() { Command = new(FunctionKind.Drive, new(61, 78)) }
            ] : [], "Проверка ответа"));
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var source = Scenario.Read<Scenario>(Read("pass.json"));
        RefusedTask(source, Read("catalog.json"));
        OutsideMap(source, Read("catalog.json"));
        Interrupted(source, Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1));
        var actor = source.Actors[0] with { Program = new("feedback", "1", External: true), ConfirmCommands = true };
        var setup = source with
        {
            Actors = [actor, source.Actors[1]], DurationUs = 10_000_000,
            Mail = new(MessageBytes: 64, LifetimeUs: 4_000_000)
        };
        foreach (bool cut in new[] { false, true })
        {
            var sender = new Sender();
            using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(setup), cut ? 0 : null);
            battle.Bind(actor.Actor, sender);
            battle.Advance(3);
            using var resumed = Episode.Resume(battle.Snapshot());
            resumed.Bind(actor.Actor, sender);
            resumed.RunToEnd();
            var feedback = sender.Inputs.SelectMany(i => i.Feedback).ToArray();
            Check.That(sender.Inputs[0].Feedback.IsEmpty &&
                sender.Inputs[1].Feedback.Any(f => f.Kind == "action-refused") &&
                feedback.Count(f => f.Kind == "action-refused") == 1 &&
                feedback.Any(f => f is { Kind: "sent", CommandId: 2 }) &&
                feedback.All(f => f.CommandId is null or 1 or 2) &&
                resumed.Events.Any(e => e.Kind == "control-refused"),
                "A program sees local failure and send progress once, using only its own operation numbers.");
            Check.That(cut
                ? feedback.Any(f => f.Kind == "unconfirmed") && feedback.All(f => f.Kind is not ("ack" or "control-answer" or "lost"))
                : feedback.Any(f => f is { Kind: "ack", CommandId: 2 }) &&
                    sender.Inputs[3].Feedback.Any(f => f is { Kind: "control-answer", CommandId: 1 }) &&
                    feedback.Count(f => f.Kind == "control-answer") == 1,
                "A received refusal and a receipt remain distinct. A missing reply conveys no remote reason.");
            using var loaded = Episode.Resume(resumed.Snapshot());
            Check.That(loaded.EventsFor(actor.Actor).Where(e => e.Kind == "decision").Select(e => e.Input)
                .SequenceEqual(sender.Inputs) &&
                loaded.EventsFor(source.Actors[1].Actor).Any(e => e.Input?.Feedback.Any(f => f.Kind == "sent") == true),
                "History restores the exact program inputs. Built-in agents receive their own feedback too.");
        }
    }

    private static void OutsideMap(Scenario source, string catalog)
    {
        using var battle = Episode.Load(catalog, Scenario.Write(source));
        string actor = source.Actors[1].Actor;
        battle.SetDirective(actor, new("К точке 200 80"));
        battle.Advance(8);
        battle.SetDirective(actor, new("К точке 120 80"));
        battle.Advance(1);
        var events = battle.EventsFor(actor);
        var refusals = events.Where(e => e.Kind == "action-refused").ToArray();
        Check.That(refusals.Select(e => e.TimeUs).SequenceEqual([2_000_000L, 5_000_000L, 8_000_000L]) &&
            refusals.All(e => e.CommandId == null && e.Detail.Contains("(200, 80) вне карты · X 0…160, Y 0…160")) &&
            events.Last(e => e.Input != null) is { CommandId: 1, Input.Feedback: [{ Kind: "action-refused" }] } &&
            battle.EventsFor(source.Actors[0].Actor).All(e => e.Kind != "action-refused"),
            "An out-of-map waypoint explains the local refusal to its sender without consuming a command number.");
    }

    private static void Interrupted(Scenario source, Build build)
    {
        var design = AssemblyDesign.Standard();
        design = design with { Connections = [.. design.Connections.Select(c => c switch
        {
            { Service: Service.Power, To: "radio" } => c with { From = "generator" },
            { Service: Service.Data, To: "radio" } => c with { Line = "tx" },
            { Service: Service.Data, From: "radio" } => c with { Line = "rx" },
            _ => c
        })] };
        var actor = source.Actors[0] with { Local = true, CanDrive = false, CanUsePayload = false,
            Addresses = [new("Группа")] };
        var reader = actor with { Actor = "Первый", Local = false, Feeds = [new(actor.Vehicle, false)], Addresses = [] };
        var setup = source with
        {
            DurationUs = 4_000_000,
            Actors = [actor, reader, reader with { Actor = "Второй" }, source.Actors[1] with { Local = true }],
            Groups = [new("Группа", ["Первый", "Второй"])],
            Resources = [new("air", 512)],
            Links = [new("a", actor.Vehicle, "Первый", ["air"], 512, 0, Multicast: true),
                new("b", actor.Vehicle, "Второй", ["air"], 512, 0, Multicast: true)],
            Outages = [new("b", 500_000, 3_000_000)]
        };
        using var run = Episode.Load(Scenario.Write(new Catalog(2, [build with { Design = design }])), Scenario.Write(setup));
        run.SendMail(actor.Actor, "Группа", "Проверка");
        run.Advance(1);
        var halfway = run.Snapshot();
        using var complete = Episode.Resume(halfway);
        complete.CutLine(actor.Vehicle, "rx");
        complete.RunToEnd();
        Check.That(complete.View("Первый").Inbox.Count == 1 && complete.View("Второй").Inbox.Count == 0 &&
            complete.EventsFor(actor.Actor).Count(e => e.Kind == "sent") == 1 &&
            complete.EventsFor(actor.Actor).All(e => e.Kind is not ("interrupted" or "lost")),
            "An incoming cable cut does not stop transmission or disclose a lost remote copy.");

        run.SetExternalPower(actor.Vehicle, false);
        using var resumed = Episode.Resume(run.Snapshot());
        resumed.SetExternalPower(actor.Vehicle, true);
        CheckInterruption(resumed);
        using var outgoing = Episode.Resume(halfway);
        outgoing.CutLine(actor.Vehicle, "tx");
        using var cut = Episode.Resume(outgoing.Snapshot());
        CheckInterruption(cut);
    }

    private static void CheckInterruption(Episode resumed)
    {
        resumed.RunToEnd();
        var log = resumed.EventsFor(resumed.Scenario.Actors[0].Actor);
        var feedback = log.Where(e => e.Input != null).SelectMany(e => e.Input!.Feedback).ToArray();
        Check.That(log.Count(e => e.Kind == "interrupted") == 1 &&
            log.First(e => e.Input?.NowUs == 1_000_000).Input!.Feedback.Any(f => f.Kind == "interrupted") &&
            feedback.Select(f => f.Kind).SequenceEqual(["queued", "sending", "interrupted"]) &&
            feedback.All(f => !f.Detail.Contains("Первый") && !f.Detail.Contains("Второй")) &&
            resumed.View("Первый").Inbox.Count == 0 && resumed.View("Второй").Inbox.Count == 0,
            "Local transmitter loss reaches the next decision once after resume, without names, retries or delivery.");
    }

    sealed class TaskSender(TaskOrder task) : IActorProgram
    {
        public readonly List<ActorView> Inputs = [];
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Inputs.Add(call.Input);
            return new(new ProgramReply(call.Id.Cycle == 1 ? [new() { Task = task }] : [], "Проверка", call.Memory));
        }
    }

    static void RefusedTask(Scenario source, string catalog)
    {
        var original = source.Actors[0];
        var supervisor = new ActorProfile(original.Side, "Старший", "", default, false, false, 1, false) { Role = ActorRole.Leader };
        var listener = supervisor with { Actor = "Слушатель" };
        var task = new TaskOrder("Группа", "Личный запрос", "Содержание отправителя", Destination: new(31, 32));
        var sender = new TaskSender(task);
        var plan = source with
        {
            DurationUs = 3_000_000,
            Actors = [original with { Superior = supervisor.Actor, Addresses = [new("Группа")],
                Program = new("task-feedback", "1", External: true) }, source.Actors[1], supervisor, listener],
            Groups = [new("Группа", [supervisor.Actor, listener.Actor])]
        };
        using var run = Episode.Load(catalog, Scenario.Write(plan));
        run.Bind(original.Actor, sender);
        run.Advance(2);
        var returned = sender.Inputs.SelectMany(i => i.Feedback).Single(f => f.Kind == "action-refused");
        Check.That(returned.Task == task && returned.CommandId == null &&
            new[] { source.Actors[1].Actor, supervisor.Actor, listener.Actor }.All(actor =>
                run.EventsFor(actor).All(e => e.Task == null && e.Input?.Feedback.All(f => f.Task == null) != false)),
            "A task refusal returns the exact submitted payload only to its sender, never the group, supervisor or opponent.");
        using var restored = Episode.Resume(run.Snapshot());
        Check.That(restored.EventsFor(original.Actor).Any(e => e.Input?.Feedback.Any(f => f.Task == task) == true),
            "Typed sender refusal evidence survives the existing archive format.");
        var old = JsonSerializer.Deserialize<OperationFeedback>("""
            {"timeUs":1,"kind":"action-refused","source":"Актор","detail":"Отказ","commandId":null}
            """, JsonSerializerOptions.Web)!;
        Check.That(old.Task == null && !JsonSerializer.SerializeToElement(old, JsonSerializerOptions.Web).TryGetProperty("task", out _),
            "Old saves and non-task consumers retain the existing feedback shape when task correlation is absent.");
    }

}
