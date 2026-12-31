using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nrtk;

static class TerraChecks
{
    sealed class Session(TerraSessionConfiguration configuration,
        Func<TerraSessionConfiguration, TerraSessionTurn, CancellationToken, Task<string>> decide) : ITerraSession
    {
        public int Disposals;
        public Task Start(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
        public Task<string> Decide(TerraSessionTurn turn, CancellationToken token) => decide(configuration, turn, token);
        public void Dispose() => Disposals++;
    }

    static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value, TerraToolJson.Options);
    static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, TerraToolJson.Options);
    static bool Preparing(TerraSessionTurn turn)
    {
        using var input = JsonDocument.Parse(turn.Text);
        var briefing = input.RootElement.GetProperty("briefing").GetProperty("result");
        WinBriefing(briefing);
        return briefing.GetProperty("preparing").GetBoolean();
    }

    static void WinBriefing(JsonElement briefing)
    {
        var contest = briefing.GetProperty("situation").GetProperty("objective").GetProperty("contest");
        string text = briefing.GetProperty("winCondition").GetString()!;
        Check.That(!string.IsNullOrWhiteSpace(text) && text.Contains(contest.GetProperty("attacking").GetBoolean()
                ? "Ваша сторона — атака." : "Ваша сторона — оборона."),
            "Actual serialized Terra input must explicitly state this side's role and winning condition.");
        var kind = Enum.Parse<BattleKind>(contest.GetProperty("kind").GetString()!, true);
        if (kind is BattleKind.Position or BattleKind.Endurance)
            Check.That(text.Contains(contest.GetProperty("captureSeconds").GetInt32() + " с"),
                "The serialized capture condition must use the actual required continuous time.");
        if (kind == BattleKind.Endurance)
            Check.That(text.Contains("учитываем") && (contest.GetProperty("attacking").GetBoolean()
                    ? text.Contains("или уничтожение") : text.Contains("сохранена хотя бы одна")),
                "Endurance must state the capture OR destruction alternative and defender survival condition.");
        if (kind == BattleKind.Flag)
            Check.That(text.Contains("подобрать упавший флаг") && text.Contains("возврат проверяется раньше подбора") &&
                    text.Contains("база атаки") && text.Contains("Доставка засчитывается"),
                "Flag briefings must explicitly describe pickup, drop, return and delivery without a scripted route.");
    }
    static string Answer => "{\"reason\":\"Проверка\"}";
    static async Task<object> Tool(TerraSessionTurn turn, string name, object? args = null) =>
        await turn.Tool(name, Args(args ?? new { }));
    static async Task ReadChanges(TerraSessionTurn turn)
    {
        int? after = null;
        while (true)
        {
            var page = Json(await Tool(turn, "changes", after == null ? new { } : (object)new { after, limit = 2 }))
                .GetProperty("result");
            if (page.GetProperty("complete").GetBoolean()) return;
            after = page.GetProperty("next").GetInt32();
        }
    }

    static Scenario Plan(Catalog catalog, Scenario pass, string mode = "grove", DecisionMode decision = DecisionMode.Comparison) =>
        TerraGame.Prepare(TerraGame.Preset(mode, catalog, pass, null), catalog) with { Mode = decision };
    static Episode Open(Catalog catalog, Scenario plan) => Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
    static void Advance(Episode run, long through)
    {
        var clock = Stopwatch.StartNew();
        while ((run.NowUs < through || run.Cycle.Opened || run.CommandRuntimeBusy?.Invoke() == true) && !run.Finished)
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Offline Terra fixture did not settle.");
            run.Advance(.1);
            if (run.Cycle.TechnicalPause && run.Cycle.Status.Any(s => s.Error != null))
                throw new InvalidOperationException(string.Join("; ", run.Cycle.Status.Select(s => s.Error)));
            if (run.Cycle.Waiting || run.CommandRuntimeBusy?.Invoke() == true) Thread.Sleep(1);
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        Isolation();
        Deadline();
        Preparation(catalog, pass);
        InvalidDraft(catalog, pass);
        Replay(catalog, pass);
        PlayerRace(catalog, pass);
        ApplicationRace(catalog, pass);
        Resume(catalog, pass);
        InactiveLieutenant(catalog, pass);
        foreach (string mode in new[] { "grove", "position", "flag", "elimination", "endurance" })
        {
            var plan = Plan(catalog, pass, mode);
            Check.That(plan.CommandModel && plan.Actors.Count(a => TerraGame.IsTerra(a.Program)) == 2 &&
                plan.Actors.Where(a => a.Vehicle.Length > 0).All(a => a.Program == ProgramSpec.Reference && a.TypedOrdersOnly),
                "All five opt-in modes retain deterministic operators and start without hidden mission programs.");
            var hq = plan.Actors.First(a => a.Program == TerraGame.Spec);
            var member = plan.Actors.First(a => a.Side == hq.Side && a.Vehicle.Length > 0 && a.ReceiveMail);
            plan = CommandPreparation.Organize(plan, hq.Actor, [new(hq with
            {
                Actor = "Лейтенант правил", Role = ActorRole.Leader, Program = TerraGame.LieutenantSpec,
                InitialInfo = "Личное задание для проверки вводных", ReceivePublicObjective = true
            }, [member.Actor], [member.Vehicle], [])]);
            using var run = Open(catalog, plan);
            foreach (var actor in plan.Actors.Where(a => TerraGame.IsTerra(a.Program)))
            {
                var announced = run.View(actor.Actor).TravelProfiles;
                Check.That(announced.Length > 0 && announced.All(p => run.KnownMapDrawing(actor.Actor, p.Vehicle) != null),
                    "Commanders may display initial drawings of their explicitly permitted own equipment before telemetry.");
                var hidden = plan.Vehicles.First(v => plan.SideOf(v.Vehicle) != actor.Side);
                Check.That(run.KnownMapDrawing(actor.Actor, hidden.Vehicle) == null,
                    "The initial equipment presentation must not discover an enemy drawing.");
                foreach (bool preparing in new[] { true, false })
                    WinBriefing(Json(TerraToolCatalog.Briefing(new(run, actor.Actor, run.View(actor.Actor), preparing, [])))
                        .GetProperty("result"));
            }
        }
    }

    static void Isolation()
    {
        var response = JsonNode.Parse("""{"model":"gpt-6.1-terra","reasoningEffort":"high","isolatedDynamicTools":true,"instructionSources":[],"thread":{"ephemeral":true,"environments":[]}}""")!;
        foreach (string effort in new[] { "high", "medium" })
        {
            response["reasoningEffort"] = effort;
            CodexSession.ConfirmIsolated(JsonSerializer.SerializeToElement(response), effort);
        }
        response["instructionSources"] = new JsonArray("/unapproved/source");
        bool rejected = false;
        try { CodexSession.ConfirmIsolated(JsonSerializer.SerializeToElement(response), "medium"); }
        catch (InvalidOperationException) { rejected = true; }
        Check.That(rejected, "A session inheriting instructions must fail before receiving a battle briefing.");
    }

    sealed class Clock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }
    sealed class Waiting : IActorProgram
    {
        public bool WaitWithoutDeadline => true;
        public readonly TaskCompletionSource<ProgramReply> Result = new();
        public CancellationToken Stop;
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) { Stop = token; return new(Result.Task); }
    }
    static void Deadline()
    {
        var actor = new ActorProfile("side", "hq", "", default, false, false, 1, false) { Program = TerraGame.Spec };
        var waiting = new Waiting();
        var clock = new Clock();
        var cycle = new DecisionCycle([actor], _ => waiting, DecisionMode.Comparison, time: clock);
        cycle.Open(1, [new("hq", 0, null, null, null, null)]);
        cycle.ReachBoundary();
        clock.Milliseconds = 300_000;
        Check.That(cycle.Collect() == null && !cycle.TechnicalPause, "Unlimited model reasoning is an ordinary wait after five minutes.");
        waiting.Result.SetResult(new([], "Готово", "{}"));
        Check.That(cycle.Collect() is [{ Reply: not null }], "A late Terra answer remains applicable without an age deadline.");
        var second = new Waiting();
        var cancelled = new DecisionCycle([actor], _ => second, DecisionMode.Comparison, time: clock);
        cancelled.Open(1, [new("hq", 0, null, null, null, null)]);
        cancelled.Abort();
        Check.That(second.Stop.IsCancellationRequested, "Exit/disconnect can cancel unlimited reasoning.");
    }

    static void Preparation(Catalog catalog, Scenario pass)
    {
        var plan = Plan(catalog, pass);
        var root = plan.Actors.First(a => a.Program == TerraGame.Spec);
        var member = plan.Actors.First(a => a.Side == root.Side && a.CanDrive && a.ReceiveMail);
        List<TerraSessionConfiguration> configurations = [];
        bool created = false, corrected = false, lieutenantBriefed = false;
        async Task<string> Decide(TerraSessionConfiguration config, TerraSessionTurn turn, CancellationToken token)
        {
            if (!Preparing(turn)) { await ReadChanges(turn); await Tool(turn, "set_interval", new { intervalUs = (long?)null }); return Answer; }
            if (config.Effort == "medium")
            {
                var situation = JsonDocument.Parse(turn.Text).RootElement.GetProperty("briefing").GetProperty("result").GetProperty("situation");
                var goal = situation.GetProperty("objective");
                lieutenantBriefed = goal.ValueKind == JsonValueKind.Object && goal.GetProperty("radiusM").GetDouble() > 0 &&
                    goal.GetProperty("center").ValueKind == JsonValueKind.Object &&
                    goal.GetProperty("contest").GetProperty("attacking").ValueKind is JsonValueKind.True or JsonValueKind.False &&
                    !string.IsNullOrWhiteSpace(goal.GetProperty("contest").GetProperty("participationRule").GetString()) &&
                    situation.GetProperty("brief").GetProperty("initialInfo").GetString()!.Contains("ЛИЧНОЕ ЗАДАНИЕ");
            }
            if (config.Actor == root.Actor && !created)
            {
                await Tool(turn, "help", new { name = "preview" });
                var invalid = Json(await Tool(turn, "preview", new { recipient = member.Actor, id = "probe", revision = 1,
                    program = new { kind = "Patrol", vehicle = member.Vehicle, route = new[] { new { x = 100, y = 100 } } } }));
                var valid = Json(await Tool(turn, "preview", new { recipient = member.Actor, id = "probe", revision = 1,
                    program = new { kind = "Patrol", vehicle = member.Vehicle, route = new[] { new { x = 100, y = 100 }, new { x = 120, y = 100 } } } }));
                corrected = !invalid.GetProperty("ok").GetBoolean() && valid.GetProperty("ok").GetBoolean();
                var result = Json(await Tool(turn, "create_detachment", new { actor = "Лейтенант проверки", prompt = "ЛИЧНОЕ ЗАДАНИЕ: наблюдай выделенный сектор.",
                    operators = new[] { member.Actor }, vehicles = new[] { member.Vehicle } }));
                Check.That(result.GetProperty("ok").GetBoolean(), "Valid detachment must be created through the real tool adapter.");
                created = true;
            }
            await Tool(turn, "ready");
            return Answer;
        }
        using var original = Open(catalog, plan);
        using var game = TerraGame.Connect(original, "", c => { configurations.Add(c); return new Session(c, Decide); }, default).GetAwaiter().GetResult();
        using var run = game.Episode;
        Check.That(!ReferenceEquals(run, original) && run.NowUs == 0 && run.Scenario.CommandOrganizationPrepared && corrected,
            "Preparation freezes a single final episode after repairable tool correction, without advancing time.");
        Check.That(lieutenantBriefed && configurations.Count(c => c.Effort == "high") == 2 && configurations.Count(c => c.Effort == "medium") == 1 &&
            run.Scenario.Actors.Single(a => a.Actor == "Лейтенант проверки") is { Role: ActorRole.Leader, InitialInfo: "ЛИЧНОЕ ЗАДАНИЕ: наблюдай выделенный сектор." },
            "Side commanders are high; a real independent medium slot receives its commander-written personal prompt.");
        Check.That(run.Events.All(e => e.Kind != "operator-order-sent") && run.CanSave,
            "Preparation sends no operator orders and the completed readiness boundary can be saved.");
    }

    static void InvalidDraft(Catalog catalog, Scenario pass)
    {
        using var original = Open(catalog, Plan(catalog, pass));
        using var draft = new TerraPreparation(original);
        string actor = original.Scenario.Actors.First(a => a.Program == TerraGame.Spec).Actor;
        draft.Ready(actor);
        string before = Scenario.Write(draft.Scenario);
        bool failed = false;
        var hq = original.Scenario.Actors.Single(a => a.Actor == actor);
        try { draft.SetDetachments(actor, [new(hq with { Actor = "Bad", InitialInfo = "Prompt" }, ["unknown operator"], [], [])]); }
        catch (ArgumentException) { failed = true; }
        Check.That(failed && before == Scenario.Write(draft.Scenario) && draft.IsReady(actor),
            "A rejected draft edit preserves both the draft and prior readiness.");
        var limited = Plan(catalog, pass) with { CommandPreparationResearchCalls = 0 };
        using var source = Open(catalog, limited);
        using var noResearch = new TerraPreparation(source);
        var context = new TerraToolContext(noResearch.Episode, actor, noResearch.Episode.View(actor), true, [], noResearch);
        var tools = new TerraToolCatalog();
        Check.That(Json(tools.Invoke(context, "help", Args(new { }))).GetProperty("ok").GetBoolean() &&
            !Json(tools.Invoke(context, "map", Args(new { }))).GetProperty("ok").GetBoolean() &&
            Json(tools.Invoke(context, "ready", Args(new { }))).GetProperty("ok").GetBoolean(),
            "Research exhaustion does not block help or readiness.");
    }

    sealed class Recorded(Episode episode, Dictionary<(long, string), ProgramReply> replies) : IActorProgram
    {
        public string FileSha256 => "";
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            var reply = replies[(call.Id.Cycle, call.Id.Actor)];
            if (reply.Actions.Any(a => a.CommandDecisionCompleted != null))
            {
                var window = episode.BeginCommandDecision(call.Id.Actor);
                int? after = null;
                while (true)
                {
                    var page = episode.ReadCommandChanges(call.Id.Actor, window.Attempt, after);
                    if (page.Complete) break;
                    after = page.Next;
                }
            }
            return new(reply);
        }
    }

    static void Replay(Catalog catalog, Scenario pass)
    {
        var plan = Plan(catalog, pass);
        var root = plan.Actors.First(a => a.Program == TerraGame.Spec);
        var member = plan.Actors.First(a => a.Side == root.Side && a.CanDrive && a.ReceiveMail);
        using var original = Open(catalog, plan);
        var start = original.Machines.Single(m => m.Vehicle == member.Vehicle).Pose.Position;
        async Task<string> Decide(TerraSessionConfiguration config, TerraSessionTurn turn, CancellationToken token)
        {
            if (Preparing(turn)) await Tool(turn, "ready");
            else
            {
                await ReadChanges(turn);
                await Tool(turn, "set_interval", new { intervalUs = (long?)null });
                if (config.Actor == root.Actor)
                    await Tool(turn, "issue", new { recipient = member.Actor, id = "replay-move", revision = 1,
                        program = new { kind = "Move", vehicle = member.Vehicle, destination = new { x = start.X + 12, y = start.Y } } });
            }
            return Answer;
        }
        using var game = TerraGame.Connect(original, "", c => new Session(c, Decide), default).GetAwaiter().GetResult();
        using var live = game.Episode;
        Advance(live, 4_000_000);
        var records = live.Events.Where(e => e.Decision?.Reply != null).ToDictionary(e => (e.Decision!.Cycle, e.Source), e => e.Decision!.Reply!);
        Check.That(records.Values.Any(r => r.Actions.Any(a => a.OperatorOrder != null)), "An accepted real ProgramReply records the issued operator order.");
        using var replay = Open(catalog, live.Scenario);
        var recorded = new Recorded(replay, records);
        foreach (var a in replay.Scenario.Actors.Where(a => TerraGame.IsTerra(a.Program))) replay.Bind(a.Actor, recorded);
        Advance(replay, live.NowUs);
        Check.That(live.Machines.Single(m => m.Vehicle == member.Vehicle).Pose == replay.Machines.Single(m => m.Vehicle == member.Vehicle).Pose &&
            live.Events.Where(e => e.Kind.StartsWith("operator-")).Select(e => (e.TimeUs, e.Kind, e.Detail))
            .SequenceEqual(replay.Events.Where(e => e.Kind.StartsWith("operator-")).Select(e => (e.TimeUs, e.Kind, e.Detail))),
            "Recorded accepted replies traverse the same real delivery/executor path and reproduce the machine consequence.");
    }

    static void PlayerRace(Catalog catalog, Scenario pass)
    {
        var plan = Plan(catalog, pass, decision: DecisionMode.Interactive);
        var root = plan.Actors.First(a => a.Program == TerraGame.Spec);
        var member = plan.Actors.First(a => a.Side == root.Side && a.CanDrive && a.ReceiveMail);
        var staged = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        int decisions = 0;
        async Task<string> Decide(TerraSessionConfiguration config, TerraSessionTurn turn, CancellationToken token)
        {
            if (Preparing(turn)) { await Tool(turn, "ready"); return Answer; }
            await ReadChanges(turn);
            if (config.Actor == root.Actor && Interlocked.Increment(ref decisions) == 1)
            {
                await Tool(turn, "issue", new { recipient = member.Actor, id = "obsolete", revision = 1,
                    program = new { kind = "Move", vehicle = member.Vehicle, destination = new { x = 300, y = 300 } } });
                staged.SetResult();
                await release.Task.WaitAsync(token);
                return Answer;
            }
            await Tool(turn, "set_interval", new { intervalUs = (long?)null });
            return Answer;
        }
        using var original = Open(catalog, plan);
        using var game = TerraGame.Connect(original, "", c => new Session(c, Decide), default).GetAwaiter().GetResult();
        using var run = game.Episode;
        var clock = Stopwatch.StartNew();
        while (!staged.Task.IsCompleted)
        {
            run.Advance(.1);
            Thread.Yield();
            if (clock.Elapsed.TotalSeconds > 10) throw new TimeoutException("Interactive staging did not begin.");
        }
        Check.That(run.NowUs > 0 && !run.CanSave, "An interactive pending model turn advances the world but blocks a false completed save.");
        run.SendPlayerMessage(root.Actor, PlayerMessageKind.Instruction, "Оставайся на месте", PlayerInstructionDuration.UntilCancelled);
        release.SetResult();
        Advance(run, run.NowUs + 2_000_000);
        Check.That(decisions >= 2 && run.Events.All(e => e.Decision?.Reply?.Actions.All(a => a.OperatorOrder?.Id != "obsolete") != false) &&
            run.PlayerInstructions(root.Actor).Single().Duration == PlayerInstructionDuration.UntilCancelled,
            "A new player instruction requires reconsideration before any unsent old intention can enter delivery.");
    }

    static void Resume(Catalog catalog, Scenario pass)
    {
        var plan = Plan(catalog, pass);
        var root = plan.Actors.First(a => a.Program == TerraGame.Spec);
        var member = plan.Actors.First(a => a.Side == root.Side && a.CanDrive && a.ReceiveMail);
        async Task<string> Decide(TerraSessionConfiguration config, TerraSessionTurn turn, CancellationToken token)
        {
            if (Preparing(turn))
            {
                if (config.Actor == root.Actor)
                {
                    var result = Json(await Tool(turn, "issue", new { recipient = member.Actor, id = "initial-resume", revision = 1,
                        program = new { kind = "Move", vehicle = member.Vehicle, destination = new { x = 300, y = 300 } } }));
                    Check.That(result.GetProperty("ok").GetBoolean(), "A valid initial order must be staged during preparation.");
                }
                await Tool(turn, "ready");
            }
            else { await ReadChanges(turn); await Tool(turn, "set_interval", new { intervalUs = (long?)null }); }
            return Answer;
        }
        using var original = Open(catalog, plan);
        using var game = TerraGame.Connect(original, "", c => new Session(c, Decide), default).GetAwaiter().GetResult();
        using var run = game.Episode;
        Check.That(run.Scenario.CommandPreparedActions.SelectMany(a => a.Actions).Count(a => a.OperatorOrder?.Id == "initial-resume") == 1 &&
            run.Events.All(e => e.Kind != "operator-order-sent"),
            "A nonempty prepared order is durable before any simulated transport starts.");
        string saved = run.Snapshot();
        using (var changed = Episode.Resume(saved))
        using (var reconnected = TerraGame.Connect(changed, "", c => new Session(c, Decide), default).GetAwaiter().GetResult())
        {
            changed.SendPlayerMessage(root.Actor, PlayerMessageKind.Instruction, "Не отправляй первоначальное движение", PlayerInstructionDuration.UntilCancelled);
            Advance(changed, 2_000_000);
            Check.That(changed.Events.Any(e => e.Kind == "command-prepared-reconsider") &&
                changed.Events.All(e => e.Kind != "operator-order-sent" || !e.Detail.Contains("initial-resume")),
                "A player instruction on the initial pause blocks stale prepared requests before their first send.");
        }
        using var resumed = Episode.Resume(saved);
        int preparations = 0;
        async Task<string> Reconnect(TerraSessionConfiguration config, TerraSessionTurn turn, CancellationToken token)
        { if (Preparing(turn)) preparations++; return await Decide(config, turn, token); }
        using var connected = TerraGame.Connect(resumed, "", c => new Session(c, Reconnect), default).GetAwaiter().GetResult();
        Check.That(ReferenceEquals(resumed, connected.Episode) && preparations == 0 &&
            resumed.Scenario.Actors.Select(a => a.Actor).SequenceEqual(run.Scenario.Actors.Select(a => a.Actor)),
            "Resume reconnects established slots without rebuilding preparation, hierarchy or deliveries.");
        Advance(resumed, 2_000_000);
        int sends = resumed.Events.Count(e => e.Kind == "operator-order-sent" && e.Detail.Contains("initial-resume"));
        Check.That(resumed.CanSave && sends == 1, "Restoring the initial pause queues the prepared order exactly once at real start.");
        using var afterSend = Episode.Resume(resumed.Snapshot());
        using var second = TerraGame.Connect(afterSend, "", c => new Session(c, Reconnect), default).GetAwaiter().GetResult();
        Advance(afterSend, 4_000_000);
        Check.That(afterSend.Events.Count(e => e.Kind == "operator-order-sent" && e.Detail.Contains("initial-resume")) == sends,
            "Restoring after initial dispatch cannot repeat the prepared request or reset its executor.");
    }

    sealed class Boundary(Episode run) : IActorProgram
    {
        public string FileSha256 => "";
        public bool WaitWithoutDeadline => true;
        public readonly TaskCompletionSource<ProgramReply> Result = new();
        public CommandDecisionWindow Window = null!;
        public long PlayerRevision, MandatoryRevision;
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Window = run.BeginCommandDecision(call.Id.Actor);
            int? after = null;
            while (true)
            {
                var page = run.ReadCommandChanges(call.Id.Actor, Window.Attempt, after);
                if (page.Complete) break;
                after = page.Next;
            }
            PlayerRevision = run.PlayerMessageRevision(call.Id.Actor);
            MandatoryRevision = run.CommandMandatoryRevision(call.Id.Actor);
            return new(Result.Task);
        }
    }

    static void ApplicationRace(Catalog catalog, Scenario pass)
    {
        var plan = Plan(catalog, pass) with { CommandOrganizationPrepared = true };
        using var run = Open(catalog, plan);
        var leaders = plan.Actors.Where(a => TerraGame.IsTerra(a.Program)).ToArray();
        var root = leaders[0];
        var member = plan.Actors.First(a => a.Side == root.Side && a.CanDrive && a.ReceiveMail);
        var initial = run.SendPlayerMessage(root.Actor, PlayerMessageKind.Instruction, "Подойди к точке");
        var programs = leaders.ToDictionary(a => a.Actor, _ => new Boundary(run));
        foreach (var (actor, program) in programs) run.Bind(actor, program);
        run.Advance(1);
        foreach (var (actor, program) in programs)
        {
            List<ActorAction> actions = [];
            if (actor == root.Actor)
            {
                actions.Add(new() { OperatorOrder = new(member.Actor, "boundary-stale", 1,
                    new(OperatorProgramKind.Move, member.Vehicle) { Destination = new(300, 300) }) });
                actions.Add(new() { CommandNotifications = new(IntervalUs: null, SetInterval: true) });
                actions.Add(new() { PlayerAcknowledgment = new(initial.Revision, "Принято") });
            }
            actions.Add(new() { CommandDecisionCompleted = new(program.Window.Attempt,
                PlayerRevision: program.PlayerRevision, MandatoryRevision: program.MandatoryRevision) });
            program.Result.SetResult(new([.. actions], "Готовое решение", "{}"));
        }
        Check.That(run.Cycle.Status.All(s => s.Ready), "The original replies are published before the final-boundary intervention.");
        run.SendPlayerMessage(root.Actor, PlayerMessageKind.Instruction, "Остановись", PlayerInstructionDuration.UntilCancelled);
        run.Advance(0);
        Check.That(run.PlayerMessages(root.Actor).Single(m => m.Number == initial.Number).State == PlayerMessageState.Pending &&
            run.Events.All(e => e.Decision?.Reply?.Actions.All(a => a.OperatorOrder?.Id != "boundary-stale") != false) &&
            run.CommandDecisionDue(root.Actor) && run.CanSave,
            "An intervention after reply publication rejects all stale outgoing/local/ack actions before actual Apply and preserves reconsideration.");
        var state = JsonDocument.Parse(run.Snapshot()).RootElement.GetProperty("CommandIntelligence")
            .GetProperty("Actors").EnumerateArray().Single(a => a.GetProperty("Actor").GetString() == root.Actor);
        Check.That(state.GetProperty("Cursor").GetInt32() == 0 && state.GetProperty("IntervalUs").GetInt64() == 120_000_000,
            "The rejected reply neither advances the read cursor nor applies its local notification change.");
    }

    static void InactiveLieutenant(Catalog catalog, Scenario pass)
    {
        var plan = Plan(catalog, pass, decision: DecisionMode.Interactive);
        string root = plan.Actors.First(a => a.Program == TerraGame.Spec).Actor;
        const string lieutenant = "Расформируемый лейтенант";
        bool created = false, close = false;
        Session? medium = null;
        async Task<string> Decide(TerraSessionConfiguration config, TerraSessionTurn turn, CancellationToken token)
        {
            if (Preparing(turn))
            {
                if (config.Actor == root && !created)
                {
                    var result = Json(await Tool(turn, "create_detachment", new { actor = lieutenant, prompt = "Ожидай уточнений, средств нет." }));
                    Check.That(result.GetProperty("ok").GetBoolean(), "Empty detachments are valid independent command slots.");
                    created = true;
                }
                await Tool(turn, "ready");
                return Answer;
            }
            await ReadChanges(turn);
            if (config.Actor == lieutenant) return await new TaskCompletionSource<string>().Task.WaitAsync(token);
            if (config.Actor == root && !close)
            {
                var result = Json(await Tool(turn, "disband_detachment", new { actor = lieutenant }));
                Check.That(result.GetProperty("ok").GetBoolean(), "The real tool stages a delivered disband request.");
                close = true;
            }
            await Tool(turn, "set_interval", new { intervalUs = (long?)null });
            return Answer;
        }
        using var original = Open(catalog, plan);
        using var game = TerraGame.Connect(original, "", c =>
        {
            var session = new Session(c, Decide);
            if (c.Effort == "medium") medium = session;
            return session;
        }, default).GetAwaiter().GetResult();
        using var run = game.Episode;
        Advance(run, 5_000_000);
        Check.That(!run.CommandActorActive(lieutenant) && game.Agents.All(a => a.Actor != lieutenant) &&
            medium!.Disposals == 1 && !run.NeedsProgram && run.CanSave,
            "Delivered closure cancels a thinking medium session without technical fallback or losing its durable identity.");
        using var restored = Episode.Resume(run.Snapshot());
        int mediumStarts = 0;
        using var connected = TerraGame.Connect(restored, "", c =>
        {
            if (c.Effort == "medium") mediumStarts++;
            return new Session(c, Decide);
        }, default).GetAwaiter().GetResult();
        Check.That(mediumStarts == 0 && !restored.NeedsProgram && connected.Agents.Length == 2 &&
            restored.Scenario.Actors.Any(a => a.Actor == lieutenant),
            "Resume preserves the closed lieutenant in history without opening a phantom model session.");
    }
}
