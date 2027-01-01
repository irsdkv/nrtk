using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Nrtk;

static class ResponsesSessionChecks
{
    sealed class Transport(Func<HttpRequestMessage, JsonElement?, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            Check.That(request.RequestUri!.Host == "api.openai.com" && request.RequestUri.Scheme == "https" &&
                request.Headers.Authorization?.ToString() == "Bearer synthetic-oauth", "Only the official endpoint receives the bound OAuth token.");
            JsonElement? body = request.Content == null ? null : JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(token));
            return await reply(request, body, token);
        }
    }
    static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, TerraToolJson.Options);
    static object Call(string name, object? args = null, string id = "call", string? space = ResponsesSession.ToolNamespace) =>
        new { type = "function_call", call_id = id, name, arguments = JsonSerializer.Serialize(args ?? new { }), @namespace = space };
    static object Answer => new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "{\"reason\":\"Проверка\"}" } } };
    static HttpResponseMessage Stream(params object[] output) => Sse(JsonSerializer.Serialize(new
        { type = "response.completed", response = new { status = "completed", output } }));
    static HttpResponseMessage Sse(string data) => new(HttpStatusCode.OK)
        { Content = new StringContent(": heartbeat\r\n\r\ndata: " + data + "\r\n\r\n", Encoding.UTF8, "text/event-stream") };
    static HttpResponseMessage Catalog() => new(HttpStatusCode.OK) { Content = new StringContent("""
        {"models":[{"slug":"hidden","display_name":"Hidden","visibility":"hide"},{"slug":"gpt-6.1-terra","display_name":"Terra","visibility":"list"},{"slug":"alternate","display_name":"Other","visibility":"list"}]}
        """) };
    static ResponsesClient Client(Transport handler) => new(_ => Task.FromResult("synthetic-oauth"),
        new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }, "synthetic-registration");
    static TerraSessionConfiguration Configuration(string actor = "HQ", string effort = "high") => new(actor, "side", effort,
        "Game instructions", [new("help", "Help", Json(new { type = "object" }))]);
    static TerraSessionTurn Turn(string text, Func<string, JsonElement, Task<object>>? tool = null) => new(text,
        Json(new { type = "object", properties = new { reason = new { type = "string" } }, required = new[] { "reason" }, additionalProperties = false }),
        tool ?? ((_, _) => Task.FromResult<object>(new { ok = true })));

    public static void Run()
    {
        ToolLoop().GetAwaiter().GetResult();
        Failures().GetAwaiter().GetResult();
        GamePath().GetAwaiter().GetResult();
        FailurePrivacy().GetAwaiter().GetResult();
    }

    static async Task ToolLoop()
    {
        int step = 0, tools = 0;
        var reasoning = new { type = "reasoning", id = "reasoning", encrypted_content = "synthetic-encrypted", summary = Array.Empty<object>() };
        var function = Call("help");
        using var transport = new Transport((request, body, requestToken) =>
        {
            if (request.Method == HttpMethod.Get) return Task.FromResult(Catalog());
            var b = body!.Value;
            Check.That(!b.GetProperty("store").GetBoolean() && b.GetProperty("stream").GetBoolean() &&
                b.GetProperty("reasoning").GetProperty("effort").GetString() == "high" &&
                b.GetProperty("tools")[0].GetProperty("type").GetString() == "namespace" &&
                b.GetProperty("tools")[0].GetProperty("name").GetString() == "nrtk" &&
                !b.TryGetProperty("previous_response_id", out _) && !b.TryGetProperty("max_output_tokens", out _),
                "Plan requests use stateless streaming, namespaced functions, selected effort and supported fields.");
            if (step++ == 0) return Task.FromResult(Stream(reasoning, function));
            if (step == 2)
            {
                var input = b.GetProperty("input");
                Check.That(input.GetArrayLength() == 4 && input[1].GetRawText() == Json(reasoning).GetRawText() &&
                    input[2].GetRawText() == Json(function).GetRawText() && input[3].GetProperty("call_id").GetString() == "call" &&
                    input[3].GetProperty("output").GetString()!.Contains("result"),
                    "A continuation preserves reasoning, exact namespaced calls and matching tool outputs.");
                return Task.FromResult(Stream(Answer));
            }
            Check.That(b.GetProperty("input").GetArrayLength() == 1 && !b.GetRawText().Contains("synthetic-encrypted"),
                "New decisions do not accumulate old transport telemetry or reasoning.");
            return Task.FromResult(Stream(Answer));
        });
        var client = Client(transport);
        var models = await client.Models(default);
        Check.That(models.Select(m => m.Slug).SequenceEqual([ResponsesSession.DefaultModel, "alternate"]), "Catalog preserves visibility and ordering.");
        using var session = new ResponsesSession(Configuration(), client, ResponsesSession.DefaultModel);
        await session.Start(default);
        await session.Decide(Turn("first", (_, _) => { tools++; return Task.FromResult<object>(new { result = "ok" }); }), default);
        await session.Decide(Turn("second"), default);
        using var other = new ResponsesSession(Configuration("Other"), client, ResponsesSession.DefaultModel);
        await other.Decide(Turn("other-headquarters"), default);
        Check.That(tools == 1 && step == 4, "Independent decisions execute each completed function exactly once.");
    }

    static async Task Failures()
    {
        string partial = JsonSerializer.Serialize(new { type = "response.output_item.done", item = Call("help") });
        foreach (var failure in new[]
        {
            (HttpStatusCode.Unauthorized, "{\"detail\":\"private-bearer-and-user-data\"}", true),
            (HttpStatusCode.TooManyRequests, "{\"error\":{\"code\":\"subscription_sharing_usage_limit_exceeded\",\"message\":\"private-bearer-and-user-data\"}}", true),
            (HttpStatusCode.OK, partial, false),
            (HttpStatusCode.OK, partial + "\n\ndata: {\"type\":\"response.failed\",\"response\":{\"error\":{\"code\":\"subscription_sharing_usage_limit_exceeded\",\"message\":\"private-bearer-and-user-data\"}}}", true),
            (HttpStatusCode.OK, "{\"type\":\"response.incomplete\",\"response\":{\"status\":\"incomplete\"}}", false)
        })
        {
            int tools = 0;
            using var transport = new Transport((_, _, _) =>
            {
                var reply = failure.Item1 == HttpStatusCode.OK ? Sse(failure.Item2) : new HttpResponseMessage(failure.Item1) { Content = new StringContent(failure.Item2) };
                reply.Headers.Add("x-request-id", "synthetic-request-id"); return Task.FromResult(reply);
            });
            var client = Client(transport);
            using var session = new ResponsesSession(Configuration(), client, ResponsesSession.DefaultModel);
            ResponsesFailure? caught = null;
            try { await session.Decide(Turn("briefing", (_, _) => { tools++; return Task.FromResult<object>(new { }); }), default); }
            catch (ResponsesFailure e) { caught = e; }
            Check.That(caught != null && !caught.ToString().Contains("private-bearer-and-user-data") && tools == 0 && transport.Requests == 1,
                "Failed/interrupted streams never execute partial functions, disclose provider bodies or retry.");
            if (failure.Item3)
            {
                Check.That(caught!.Status == failure.Item1 && caught.RequestId == "synthetic-request-id", "Failure retains safe HTTP status/request id even after SSE begins.");
                using var sibling = new ResponsesSession(Configuration("Sibling"), client, ResponsesSession.DefaultModel);
                try { await sibling.Decide(Turn("other"), default); } catch (ResponsesFailure) { }
                Check.That(transport.Requests == 1, "Auth/quota failure stops new requests from other headquarters on this account.");
                client.Resume();
                try { await sibling.Decide(Turn("explicit-reconnect"), default); } catch (ResponsesFailure) { }
                Check.That(transport.Requests == 2, "Explicit reconnection alone reopens this account route.");
            }
        }
        foreach (string? space in new[] { "foreign", null })
        {
            int tools = 0;
            using var transport = new Transport((_, _, _) => Task.FromResult(Stream(Call("help", space: space))));
            using var session = new ResponsesSession(Configuration(), Client(transport), ResponsesSession.DefaultModel);
            bool rejected = false;
            try { await session.Decide(Turn("briefing", (_, _) => { tools++; return Task.FromResult<object>(new { }); }), default); }
            catch (ResponsesFailure) { rejected = true; }
            Check.That(rejected && tools == 0, "A function outside the declared namespace cannot access the game.");
        }
        using var cancellation = new CancellationTokenSource();
        using var pendingTransport = new Transport(async (_, _, token) => { await Task.Delay(Timeout.Infinite, token); return Stream(Answer); });
        using var pendingSession = new ResponsesSession(Configuration(), Client(pendingTransport), ResponsesSession.DefaultModel);
        var pending = pendingSession.Decide(Turn("briefing"), cancellation.Token);
        cancellation.Cancel();
        bool cancelled = false;
        try { await pending; } catch (OperationCanceledException) { cancelled = true; }
        Check.That(cancelled && pendingTransport.Requests == 1, "Explicit cancellation stops the request without automatic retry or a game deadline.");
        pendingSession.Dispose(); pendingSession.Dispose();
        int recoveryStep = 0, recoveryTools = 0;
        using var recoveryTransport = new Transport((_, _, _) => Task.FromResult(recoveryStep++ switch
        {
            0 => Sse(partial),
            1 => Stream(Call("help")),
            _ => Stream(Answer)
        }));
        var recoveryClient = Client(recoveryTransport);
        var recoveryTurn = Turn("briefing", (_, _) => { recoveryTools++; return Task.FromResult<object>(new { ok = true }); });
        using (var failed = new ResponsesSession(Configuration(), recoveryClient, ResponsesSession.DefaultModel))
        {
            try { await failed.Decide(recoveryTurn, default); } catch (ResponsesFailure) { }
        }
        Check.That(recoveryTools == 0, "Interrupted partial function is not accepted before explicit recovery.");
        using var recovered = new ResponsesSession(Configuration(), recoveryClient, ResponsesSession.DefaultModel);
        await recovered.Decide(recoveryTurn, default);
        Check.That(recoveryStep == 3 && recoveryTools == 1, "A fresh session after explicit recovery applies only the newly completed tool once.");
    }
    static async Task GamePath()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var preset = TerraGame.Preset("grove", catalog, Scenario.Read<Scenario>(Read("pass.json")), null);
        preset = preset with { PlayerSide = preset.Goals.First().Side, Mode = DecisionMode.Comparison };
        var plan = TerraGame.Prepare(preset, catalog, TerraProvider.ChatGptPlan, ResponsesSession.DefaultModel);
        var root = plan.Actors.First(a => a.Program.Id == "chatgpt-terra");
        var member = plan.Actors.First(a => a.Side == root.Side && a.CanDrive && a.ReceiveMail);
        const string lieutenant = "Native lieutenant";
        bool created = false;
        var seen = new Dictionary<string, string>();
        using var source = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        var start = source.Machines.Single(m => m.Vehicle == member.Vehicle).Pose.Position;
        using var transport = new Transport((request, body, _) =>
        {
            if (request.Method == HttpMethod.Get) return Task.FromResult(Catalog());
            var input = body!.Value.GetProperty("input");
            using var text = JsonDocument.Parse(input[0].GetProperty("content").GetString()!);
            var brief = text.RootElement.GetProperty("briefing").GetProperty("result");
            string actor = brief.GetProperty("actor").GetString()!;
            lock (seen) seen[actor] = body.Value.GetProperty("reasoning").GetProperty("effort").GetString()!;
            foreach (var item in input.EnumerateArray().Where(i => i.TryGetProperty("type", out var type) && type.GetString() == "function_call_output"))
            {
                using var result = JsonDocument.Parse(item.GetProperty("output").GetString()!);
                Check.That(result.RootElement.GetProperty("ok").GetBoolean(), "The synthetic model's real game tool must succeed.");
            }
            if (input.GetArrayLength() > 1) return Task.FromResult(Stream(new
            {
                type = "message", role = "assistant", content = new[] { new { type = "output_text", text = JsonSerializer.Serialize(new { reason = "Own plan for " + actor }) } }
            }));
            if (!brief.GetProperty("preparing").GetBoolean())
                return Task.FromResult(Stream(Call("set_interval", new { intervalUs = (long?)null })));
            if (actor == root.Actor && !created)
            {
                created = true;
                return Task.FromResult(Stream(Call("create_detachment", new { actor = lieutenant, prompt = "Личное задание: переместить выделенную машину.",
                    operators = new[] { member.Actor }, vehicles = new[] { member.Vehicle } }, "create"), Call("ready", id: "ready")));
            }
            if (actor == lieutenant)
                return Task.FromResult(Stream(Call("issue", new { recipient = member.Actor, id = "native-move", revision = 1,
                    program = new { kind = "Move", vehicle = member.Vehicle, destination = new { x = start.X + 12, y = start.Y } } }, "issue"), Call("ready", id: "ready")));
            return Task.FromResult(Stream(Call("ready")));
        });
        using var game = await TerraGame.ConnectPlan(source, Client(transport), default);
        using var run = game.Episode;
        Check.That(seen.Count == 3 && seen[lieutenant] == "medium" && seen.Where(p => p.Key != lieutenant).All(p => p.Value == "high") &&
            run.Scenario.Actors.Single(a => a.Actor == lieutenant).Program.Id == "chatgpt-terra-lieutenant" &&
            run.Scenario.CommandPreparedActions.SelectMany(a => a.Actions).Any(a => a.OperatorOrder?.Id == "native-move"),
            "Native HTTP reaches both high headquarters and independent medium lieutenant through real tools without a CLI.");
        string save = run.Snapshot();
        using var restored = Episode.Resume(save);
        foreach (var actor in restored.Scenario.Actors.Where(a => TerraGame.IsTerra(a.Program)))
        {
            var ownPlans = restored.Scenario.CommandPreparationMessages.Where(m => m.Kind == "plan" && m.Recipient == actor.Actor).ToArray();
            var brief = Json(TerraToolCatalog.Briefing(new(restored, actor.Actor, restored.View(actor.Actor), false, [])))
                .GetProperty("result").GetProperty("preparationMessages");
            Check.That(ownPlans.Length > 0 && ownPlans.All(m => m.Sender == actor.Actor && m.Text == "Own plan for " + actor.Actor) &&
                brief.EnumerateArray().All(m => m.GetProperty("sender").GetString() == actor.Actor),
                "Only accepted own preparation plans survive into that actor's briefing and restored history.");
        }
        Check.That(!save.Contains("synthetic-oauth") && !save.Contains("synthetic-registration"),
            "Account tokens, registrations and consent are never written to game history/saves.");
        Check.That(TerraGame.ProviderFor(restored.Scenario) == TerraProvider.ChatGptPlan &&
            TerraGame.ModelFor(restored.Scenario) == ResponsesSession.DefaultModel && restored.NeedsProgram,
            "Save/restore retains provider/model and requires renewed external consent.");
        bool refused = false;
        try { await TerraGame.Connect(restored, default); } catch (InvalidOperationException) { refused = true; }
        Check.That(refused, "Restored native battles require an explicitly bound account and never fall back to Codex.");
        using var reconnected = await TerraGame.ConnectPlan(restored, Client(transport), default);
        var clock = Stopwatch.StartNew();
        while (restored.NowUs < 4_000_000 || restored.Cycle.Opened || reconnected.Busy)
        {
            if (clock.Elapsed.TotalSeconds > 15) throw new TimeoutException("Synthetic native game path did not settle.");
            restored.Advance(.1);
            if (restored.Cycle.Waiting || reconnected.Busy) Thread.Sleep(1);
        }
        Check.That(restored.Events.Any(e => e.Kind == "operator-order-sent" && e.Detail.Contains("native-move")) &&
            restored.Events.Any(e => e.Kind == "operator-order-status" && e.Detail.Contains("native-move") && e.Detail.Contains("Accepted")) &&
            restored.Machines.Single(m => m.Vehicle == member.Vehicle).Pose.Position != start,
            "Native lieutenant decision traverses real simulator delivery/admission and moves the machine after restored consent.");
    }

    static async Task FailurePrivacy()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var preset = TerraGame.Preset("grove", catalog, Scenario.Read<Scenario>(Read("pass.json")), null);
        preset = preset with { PlayerSide = preset.Goals.First().Side };
        var plan = TerraGame.Prepare(preset, catalog, TerraProvider.ChatGptPlan);
        string hiddenHeadquarters = plan.Actors.Single(a => a.Program.Id == "chatgpt-terra" && a.Side != plan.PlayerSide).Actor;
        const string hidden = "PRIVATE_OPPONENT_LIEUTENANT";
        bool created = false;
        using var source = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        using var transport = new Transport((request, body, _) =>
        {
            if (request.Method == HttpMethod.Get) return Task.FromResult(Catalog());
            var input = body!.Value.GetProperty("input");
            using var text = JsonDocument.Parse(input[0].GetProperty("content").GetString()!);
            string actor = text.RootElement.GetProperty("briefing").GetProperty("result").GetProperty("actor").GetString()!;
            if (actor == hidden) return Task.FromResult(Sse("{\"type\":\"response.failed\",\"response\":{\"error\":{\"code\":\"subscription_sharing_usage_unavailable\"}}}"));
            if (input.GetArrayLength() > 1) return Task.FromResult(Stream(Answer));
            if (actor == hiddenHeadquarters && !created)
            {
                created = true;
                return Task.FromResult(Stream(Call("create_detachment", new { actor = hidden, prompt = "Private assignment" }, "create"), Call("ready", id: "ready")));
            }
            return Task.FromResult(Stream(Call("ready")));
        });
        IOException? failure = null;
        try { using var ignored = await TerraGame.ConnectPlan(source, Client(transport), default); }
        catch (IOException error) { failure = error; }
        Check.That(created && failure != null && !failure.Message.Contains(hidden) && failure.Message.Contains("Командование другой стороны") &&
            failure.Message.Contains("subscription_sharing_usage_unavailable"),
            "A hidden opposing lieutenant failure keeps safe provider diagnostics without exposing its private identity to the player.");
    }
}
