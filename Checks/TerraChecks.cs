using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nrtk;

static class TerraChecks
{
    // No model, credentials or external processes in the offline suite.
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        Isolation();
        Modes(catalog, pass);
        Reports(catalog, pass);
        Recovery(catalog, pass);
        RejectedAssignments(catalog, pass);
        RefusedOperations(catalog, pass);
        var plan = TerraGame.Prepare(PreparedBattles.Grove(pass, catalog, null), catalog);
        using var episode = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        var leaders = plan.Actors.Where(a => a.Program.External).ToArray();
        Check.That(leaders.Length == 2 && leaders.Select(c => c.Side).Distinct().Count() == 2 &&
            leaders.All(c => c.Role == ActorRole.Commander && c.Vehicle == "" && c.Program == TerraGame.Spec) &&
            plan.Actors.Where(a => a.Vehicle != "").All(a => a.Program == ProgramSpec.Reference),
            "Only two independent commanders use Terra. Machine operators retain their programs.");

        var red = leaders.Single(c => c.Side == "Север");
        var answer = new TaskCompletionSource<string>();
        string? snapshot = null;
        var program = new TerraCommander((brief, _) => { snapshot = brief; return answer.Task; }, "", plan, red);
        var view = episode.View(red.Actor);
        var call = new ProgramCall(new(Guid.NewGuid(), 1, red.Actor, 1), view, "{}");
        var waiting = program.DecideAsync(call, default);
        Check.That(waiting.IsCompletedSuccessfully && waiting.Result.Actions.Length == 0,
            "A model turn must not stall the interactive clock.");
        var offered = JsonSerializer.Deserialize<JsonElement>(snapshot!).GetProperty("operators").EnumerateArray()
            .Select(a => a.GetProperty("actor").GetString()).ToArray();
        Check.That(offered.Contains("Альфа") && !offered.Contains("Бета") && !offered.Contains("Смена"),
            "The briefing cannot expose opponents or offer a reserve before its first report.");
        answer.SetResult("""
            {"reason":"Проверка","orders":[
              {"actor":"Бета","action":"move","x":310,"y":320},
              {"actor":"Смена","action":"move","x":310,"y":320},
              {"actor":"Вектор","action":"move","x":-2,"y":320},
              {"actor":"Альфа","action":"move","x":310,"y":320}]}
            """);
        var result = program.DecideAsync(call with { Id = call.Id with { Cycle = 2 } }, default).Result;
        Check.That(result.Actions is [{ Command: null, Task: { Recipient: "Альфа", Operation: TaskOperation.Assign } }],
            "Terra can issue only eligible own-side tasks, never drive directly.");
        var paused = new TaskCompletionSource<string>();
        var stale = new TerraCommander((_, _) => paused.Task, "", plan, red);
        _ = stale.DecideAsync(call, default);
        paused.SetResult(answer.Task.Result);
        var changed = view with { Brief = view.Brief with { DirectiveRevision = view.Brief.DirectiveRevision + 1 } };
        Check.That(stale.DecideAsync(call with { Input = changed }, default).Result.Actions.Length == 0,
            "A new player directive invalidates outstanding suggestions.");
    }

    sealed class Session(Func<string, string>? reply = null) : ITerraSession
    {
        public int Calls, Disposals;
        public bool Fail, FailStart;
        public readonly List<string> Briefs = [];
        public Task Start(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return FailStart ? Task.FromException(new IOException("Start failed")) : Task.CompletedTask;
        }
        public Task<string> Decide(string text, JsonElement schema)
        {
            Calls++;
            Briefs.Add(text);
            return Fail ? Task.FromException<string>(new IOException("CLI exited")) :
                Task.FromResult(reply?.Invoke(text) ?? "{\"reason\":\"План\",\"orders\":[]}");
        }
        public void Dispose() => Disposals++;
    }

    static string Order(string actor, string action = "move", int x = 310) =>
        JsonSerializer.Serialize(new { reason = "Проверка", orders = new[] { new { actor, action, x, y = action == "plan" ? 0 : 320 } } });

    static void Isolation()
    {
        var valid = JsonNode.Parse("""
            {"model":"gpt-6.1-terra","reasoningEffort":"medium","isolatedDynamicTools":true,
             "instructionSources":[],"thread":{"ephemeral":true,"environments":[]}}
            """)!;
        CodexSession.ConfirmIsolated(JsonSerializer.SerializeToElement(valid));
        foreach (string key in new[] { "isolatedDynamicTools", "instructionSources", "environments", "ephemeral", "reasoningEffort" })
        {
            var old = valid.DeepClone();
            if (key is "environments" or "ephemeral") old["thread"]!.AsObject().Remove(key);
            else old.AsObject().Remove(key);
            bool rejected = false;
            try { CodexSession.ConfirmIsolated(JsonSerializer.SerializeToElement(old)); }
            catch (InvalidOperationException) { rejected = true; }
            Check.That(rejected, $"No briefing may follow a missing isolation confirmation: {key}.");
        }
        foreach (bool environment in new[] { true, false })
        {
            var inherited = valid.DeepClone();
            if (environment) inherited["thread"]!["environments"] = new JsonArray("inherited");
            else inherited["instructionSources"] = new JsonArray("AGENTS.md");
            bool rejected = false;
            try { CodexSession.ConfirmIsolated(JsonSerializer.SerializeToElement(inherited)); }
            catch (InvalidOperationException) { rejected = true; }
            Check.That(rejected, "An inherited environment or instruction source prevents sending game data.");
        }
    }

    static void Modes(Catalog catalog, Scenario pass)
    {
        foreach (string mode in new[] { "grove", "position", "flag", "elimination", "endurance" })
        {
            var plan = TerraGame.Prepare(TerraGame.Preset(mode, catalog, pass, null), catalog);
            using var run = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
            using var game = TerraGame.Connect(run, "", () => new Session(), default).GetAwaiter().GetResult();
            var leaders = plan.Actors.Where(a => a.Program == TerraGame.Spec).ToArray();
            foreach (var lead in leaders)
            {
                var source = lead.Feeds.Single(f => f.Live).Source;
                var operatorProfile = plan.Actors.Single(a => a.Side == lead.Side && a.Vehicle == source &&
                    a.Feeds.Any(f => f.Source == source && f.Live));
                Check.That(plan.Functions.Any(f => f.Vehicle == source && f.Function == FunctionKind.Camera &&
                    f.Actor == operatorProfile.Actor) && !plan.Stock.Any(s => s.Kind == StockKind.Equipment && s.Id == source) &&
                    operatorProfile.Addresses.Any(a => a.Address == lead.Actor && a.CanSend) &&
                    operatorProfile.Charter.EndsWith($"Доложи {lead.Actor}"),
                    $"{mode}: headquarters subscribes to a fielded friendly observation capability.");
            }
            run.Advance(8);
            foreach (var lead in leaders.Where(_ => mode != "endurance"))
                Check.That(run.View(lead.Actor).Streams.Any(s => s.Slice.Source == lead.Feeds.Single(f => f.Live).Source &&
                    s.Slice.SampleUs > 0), $"{mode}: actual scenario links deliver the observation stream to headquarters.");
            Check.That(!run.Cycle.TechnicalPause, $"{mode}: offline headquarters cooperate with built-in operators.");
        }
    }

    static void Reports(Catalog catalog, Scenario pass)
    {
        var original = PreparedEndurance.Create(pass, catalog, null);
        var plan = TerraGame.Prepare(original, catalog) with { Mode = DecisionMode.Comparison };
        var leads = plan.Actors.Where(a => a.Program == TerraGame.Spec).ToArray();
        var observers = leads.ToDictionary(a => a.Actor, a => plan.Actors.Single(o =>
            o.Vehicle == a.Feeds.Single(f => f.Live).Source));
        var positions = plan.Vehicles.ToArray();
        foreach (var lead in leads)
        {
            var observer = observers[lead.Actor];
            var source = positions.Single(v => v.Vehicle == observer.Vehicle);
            var target = plan.Actors.First(a => a.Side != lead.Side && a.CanDrive && a.Superior != null &&
                a.Flight == null && !plan.Stock.Any(s => s.Kind == StockKind.Equipment && s.Id == a.Vehicle));
            int index = Array.FindIndex(positions, p => p.Vehicle == target.Vehicle);
            var where = source.Start.Position;
            // A real test vehicle is visible to the real sensor. No Contact or
            // delivered view is injected; all original links/lifetimes remain.
            positions[index] = positions[index] with { Start = new(new(where.X + (lead.Side == "Север" ? 35 : -35), where.Y), 0) };
        }
        plan = plan with { Vehicles = positions };
        Check.That(plan.Links.SequenceEqual(original.Links) && plan.Live == original.Live && plan.Mail == original.Mail &&
            original.Actors.All(a => plan.Actors.Single(p => p.Actor == a.Actor).Role == a.Role),
            "Terra reporting preserves ordinary Endurance links, lifetimes and built-in operator roles.");
        using var run = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        var byActor = leads.ToDictionary(a => a.Actor, _ => new Session());
        var sessions = new Queue<Session>(leads.Select(a => byActor[a.Actor]));
        using var game = TerraGame.Connect(run, "", () => sessions.Dequeue(), default).GetAwaiter().GetResult();
        bool Delivered(ActorProfile lead) => run.View(lead.Actor).Inbox.Any(m =>
            m.Sender == observers[lead.Actor].Actor && m.Forwarded != null);
        long budget = plan.Mail.LifetimeUs + plan.IntervalUs;
        while (run.NowUs < budget && !leads.All(Delivered)) run.Advance(1);
        Check.That(leads.All(Delivered), "Both Endurance observers deliver their own actual sensor reports through ordinary mail.");
        while (run.Cycle.Waiting) run.Advance(0);
        foreach (var lead in leads) run.SetDirective(lead.Actor, new("Оцени полученный доклад"));
        run.Advance(1);
        foreach (var lead in leads)
        {
            var received = run.View(lead.Actor).Inbox.First(m => m.Sender == observers[lead.Actor].Actor && m.Forwarded != null);
            var brief = JsonSerializer.Deserialize<JsonElement>(byActor[lead.Actor].Briefs.Last());
            var report = brief.GetProperty("reports").EnumerateArray().First(m => m.GetProperty("sender").GetString() == received.Sender);
            Check.That(report.GetProperty("forwarded").GetProperty("source").GetString() == received.Forwarded!.Source &&
                report.GetProperty("forwarded").GetProperty("sampleUs").GetInt64() == received.Forwarded.SampleUs &&
                Math.Abs(report.GetProperty("ageSeconds").GetDouble() -
                    (brief.GetProperty("seconds").GetDouble() - received.Forwarded.SampleUs / 1e6)) < 1e-9,
                "The model sees a delivered own-side report with its source and original measurement age, never a refreshed world position.");
        }
    }

    static void Recovery(Catalog catalog, Scenario pass)
    {
        const string digest = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var plan = TerraGame.Prepare(PreparedBattles.Grove(pass, catalog, null), catalog) with
            { Mode = DecisionMode.Comparison, PlayerSide = "Север" };
        var leaders = plan.Actors.Where(a => a.Program == TerraGame.Spec).ToArray();
        plan = plan with { Actors = [.. plan.Actors.Select(a => a == leaders[1] ? a with { OpponentFileSha256 = digest } : a)] };
        using var run = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        var healthy = new Session(_ => Order("Альфа"));
        var failed = new Session { Fail = true };
        var badStart = new Session { FailStart = true };
        var recovered = new Session();
        var sessions = new Queue<Session>([healthy, failed, badStart, recovered]);
        using var game = TerraGame.Connect(run, digest, () => sessions.Dequeue(), default).GetAwaiter().GetResult();
        run.Advance(1);
        string actor = leaders[1].Actor;
        var held = run.Cycle.Status.Single(s => s.Id.Actor == leaders[0].Actor);
        var broken = run.Cycle.Status.Single(s => s.Id.Actor == actor);
        Check.That(run.Cycle.TechnicalPause && held.Ready && broken.Error == "CLI exited" &&
            !run.CanBind(actor) && game.CanReconnect(actor) && !game.CanReconnect(leaders[0].Actor),
            "A failed opponent transport can reconnect without replacing its bound program or healthy peer.");
        try { game.Reconnect(actor, default).GetAwaiter().GetResult(); }
        catch (IOException) { }
        Check.That(badStart.Disposals == 1 && failed.Disposals == 0 && healthy.Disposals == 0 &&
            game.CanReconnect(actor), "A failed reconnect leaves the previous binding and healthy session intact.");
        game.Reconnect(actor, default).GetAwaiter().GetResult();
        Check.That(failed.Disposals == 1 && healthy.Disposals == 0 && recovered.Calls == 0 &&
            run.Cycle.Status.Single(s => s.Id.Actor == leaders[0].Actor) == held,
            "Explicit reconnect starts no turn and preserves the actual healthy held reply.");
        Check.That(run.Cycle.Retry(actor), "The existing Retry action resumes the failed held call.");
        run.Advance(0);
        var retried = run.Events.Single(e => e.Source == actor && e.Decision?.Attempt == 2);
        Check.That(healthy.Calls == 1 && recovered.Calls == 1 && !run.Cycle.TechnicalPause && run.CanSave &&
            retried.Input!.NowUs == 0 && retried.Decision!.Memory == "{}" &&
            run.Events.Count(e => e.Source == leaders[0].Actor && e.Decision?.Cycle == 1) == 1,
            "Recovery retries the frozen input/memory once and does not rerun the healthy commander.");
        using var resumed = Episode.Resume(run.Snapshot());
        Check.That(resumed.NeedsProgram && resumed.Events.Count == run.Events.Count && recovered.Calls == 1,
            "Restoring a Terra save remains inert until explicit connection; no session is resumed automatically.");
    }

    static void RejectedAssignments(Catalog catalog, Scenario pass)
    {
        foreach (bool changed in new[] { false, true })
        {
            var plan = TerraGame.Prepare(PreparedBattles.Grove(pass, catalog, null), catalog) with { Mode = DecisionMode.Comparison };
            var headquarters = plan.Actors.First(a => a.Program == TerraGame.Spec);
            string hub = plan.Terminals.Single(t => t.Addresses?.Contains(headquarters.Actor) == true).Id;
            plan = plan with
            {
                Mail = plan.Mail with { MaxPending = 1, LifetimeUs = 4_000_000 },
                Outages = [.. plan.Outages, .. plan.Links.Where(l => l.To == hub)
                    .Select(l => new LinkOutage(l.Id, 0, 2_000_000))]
            };
            using var run = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
            var leads = plan.Actors.Where(a => a.Program == TerraGame.Spec).ToArray();
            int calls = 0;
            var red = new Session(_ => Order("Вектор", x: changed && calls++ > 0 ? 312 : 310));
            var sessions = new Queue<Session>([red, new Session()]);
            using var game = TerraGame.Connect(run, "", () => sessions.Dequeue(), default).GetAwaiter().GetResult();
            run.SendMail(leads[0].Actor, "Линия", "Занять очередь", confirm: true);
            run.Advance(2);
            var refusal = run.EventsFor(leads[0].Actor).Single(e => e.Kind == "action-refused" && e.Task != null);
            Check.That(refusal.Task is { Recipient: "Вектор", Operation: TaskOperation.Assign } &&
                run.Cycle.Memory(leads[0].Actor)!.Contains("\"Refused\":true"),
                "A real local queue refusal carries only its sender's exact task and persists even before the next model turn.");
            run.Advance(64);
            var orders = run.EventsFor(leads[0].Actor).Where(e => e.Decision?.Reply != null)
                .SelectMany(e => e.Decision!.Reply!.Actions).Select(a => a.Task).OfType<TaskOrder>().ToArray();
            Check.That(orders is [{ Operation: TaskOperation.Assign }, { Operation: TaskOperation.Assign }] &&
                orders[0].Id == orders[1].Id && orders[1].Destination!.Value.X == (changed ? 312 : 310) &&
                run.View("Вектор").Brief.Tasks.Any(t => t.Id == orders[1].Id),
                "After refusal the same or revised explicit choice assigns again and can reach the ordinary operator.");
        }
    }

    static void RefusedOperations(Catalog catalog, Scenario pass)
    {
        var plan = TerraGame.Prepare(PreparedBattles.Grove(pass, catalog, null), catalog);
        using var run = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        var lead = plan.Actors.First(a => a.Program == TerraGame.Spec);
        string response = Order("Альфа");
        var program = new TerraCommander((_, _) => Task.FromResult(response), "", plan, lead);
        var call = new ProgramCall(new(Guid.NewGuid(), 1, lead.Actor, 1), run.View(lead.Actor), "{}");
        var first = program.DecideAsync(call, default).Result;
        response = Order("Альфа", x: 312);
        var next = call with { Id = call.Id with { Cycle = 2 }, Input = call.Input with { NowUs = 60_000_000 }, Memory = first.Memory };
        var amendment = program.DecideAsync(next, default).Result;
        var rejected = next.Input with { NowUs = 120_000_000, Feedback = [new(61_000_000, "action-refused", lead.Actor,
            "Поручение не отправлено", null) { Task = amendment.Actions.Single().Task }] };
        var retried = program.DecideAsync(next with { Input = rejected, Memory = amendment.Memory }, default).Result;
        Check.That(retried.Actions.Single().Task == amendment.Actions.Single().Task,
            "A known local amendment refusal permits an explicit same-point retry with the original task identity.");
        response = Order("Альфа", "plan", 0);
        var cancel = program.DecideAsync(next with { Input = call.Input with { NowUs = 180_000_000 }, Memory = retried.Memory }, default).Result;
        var cancelFailed = call.Input with { NowUs = 240_000_000, Feedback = [new(181_000_000, "action-refused", lead.Actor,
            "Поручение не отправлено", null) { Task = cancel.Actions.Single().Task }] };
        var cancelRetry = program.DecideAsync(next with { Input = cancelFailed, Memory = cancel.Memory }, default).Result;
        Check.That(cancelRetry.Actions.Single().Task == cancel.Actions.Single().Task,
            "A known local cancellation refusal retains the task identity for an explicit retry.");
    }

}
