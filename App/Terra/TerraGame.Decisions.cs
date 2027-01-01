using System.Text.Json;

namespace Nrtk;

internal sealed partial class TerraGame
{
    readonly Dictionary<string, List<ActorAction>> prepared = [];
    readonly Dictionary<string, PlayerMessageAcknowledgment> preparedAcknowledgments = [];
    bool preparedStarted;
    sealed record Reply(string Reason);

    Episode Current => preparation?.Episode ?? episode;
    bool Active(string actor) => Current.Scenario.Actors.Any(a => a.Actor == actor) && Current.CommandActorActive(actor);
    IReadOnlyList<ActorAction> PriorRequests(string actor) => prepared.TryGetValue(actor, out var prior) ? prior :
        episode.Scenario.CommandPreparedActions.FirstOrDefault(a => a.Actor == actor)?.Actions ?? [];
    object Brief(Turn turn, ActorView view) => TerraToolCatalog.Briefing(new(Current, turn.Actor, view,
        turn.Preparing, turn.Actions, preparation, turn.Window, PriorRequests(turn.Actor)));

    void Begin(Headquarters h, ActorView view, bool preparing)
    {
        var current = Current;
        var window = preparing ? null : current.BeginCommandDecision(h.Profile.Actor);
        var turn = new Turn(h.Profile.Actor, preparing, window, current.PlayerMessageRevision(h.Profile.Actor),
            current.CommandMandatoryRevision(h.Profile.Actor), preparation?.Revision(h.Profile.Actor) ?? 0, lifetime.Token);
        h.Turn = turn;
        string? update = preparing && prepared.ContainsKey(h.Profile.Actor)
            ? $"Текущая редакция подготовки {turn.PreparationRevision} не подтверждена. Не выполнено обязательное действие ready. " +
                "Проверь актуальные вводные, прежние preparedRequests и ответы инструментов; заверши нужные исправления, " +
                "вызови ready({}), затем верни итоговый JSON. Текст о готовности в reason сам по себе не подтверждает ready."
            : null;
        StartResponse(h, turn, view, update);
    }

    void StartResponse(Headquarters h, Turn turn, ActorView view, string? update)
    {
        h.Wakes = TerraWakeCounts.For(turn.Window);
        string text = JsonSerializer.Serialize(new { update, briefing = Brief(turn, view) }, TerraToolJson.Options);
        turn.Response = h.Session.Decide(new(text, ReplySchema,
            (name, args) => Enqueue(turn, name, args)), turn.Stop.Token);
        Report(h, turn.Preparing ? "Подготовка" : "Решение", false,
            turn.Preparing ? "Изучает разрешённые вводные и готовит сторону." : "Модель принимает решение.");
    }

    Task<object> Enqueue(Turn turn, string name, JsonElement args)
    {
        var reply = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (disposed || turn.Stop.IsCancellationRequested) { reply.SetCanceled(); return reply.Task; }
        requests.Enqueue(new(turn, name, args.Clone(), reply));
        requested.Release();
        return reply.Task;
    }

    bool UpdateRequired(Turn turn) => turn.PlayerRevision != Current.PlayerMessageRevision(turn.Actor) ||
        turn.MandatoryRevision != Current.CommandMandatoryRevision(turn.Actor) ||
        turn.PreparationRevision != (preparation?.Revision(turn.Actor) ?? 0);

    void AcceptUpdate(Turn turn)
    {
        turn.Actions.Clear();
        turn.PlayerRevision = Current.PlayerMessageRevision(turn.Actor);
        turn.MandatoryRevision = Current.CommandMandatoryRevision(turn.Actor);
        turn.PreparationRevision = preparation?.Revision(turn.Actor) ?? 0;
    }

    public void Pump()
    {
        if (disposed) return;
        foreach (var h in headquarters.Values.Where(h => h.Active && !Active(h.Profile.Actor)))
        {
            long? attempt = h.Turn?.Window?.Attempt ?? h.Completed?.Actions
                .FirstOrDefault(a => a.CommandDecisionCompleted != null)?.CommandDecisionCompleted?.Attempt;
            if (attempt is { } number) Current.CompleteCommandDecision(h.Profile.Actor, number, false);
            h.Turn?.Completion.TrySetResult(new([], "Отряд расформирован", "{}"));
            Close(h);
            h.Active = false;
            Report(h, "Закрыт", false, "Участник больше не принимает решения.");
        }
        if (preparation == null && (episode.Finished || episode.TechnicallyStopped))
        {
            foreach (var h in headquarters.Values)
            {
                long? attempt = h.Turn?.Window?.Attempt ?? h.Completed?.Actions
                    .FirstOrDefault(a => a.CommandDecisionCompleted != null)?.CommandDecisionCompleted?.Attempt;
                if (attempt is { } number) episode.CompleteCommandDecision(h.Profile.Actor, number, false);
                h.Turn?.Completion.TrySetResult(new([], "Бой завершён", "{}"));
                h.Active = false;
                Report(h, "Завершено", false, "Бой завершён.");
            }
            Dispose();
            return;
        }
        if (preparation == null && !preparedStarted && !episode.Paused && episode.NowUs == 0)
        {
            foreach (var actions in episode.Scenario.CommandPreparedActions)
            {
                // A restart has a fresh revision sequence; only a newer input
                // supersedes the confirmed original preparation.
                bool changed = actions.PlayerRevision is { } player && episode.PlayerMessageRevision(actions.Actor) > player ||
                    actions.MandatoryRevision is { } mandatory && episode.CommandMandatoryRevision(actions.Actor) > mandatory;
                if (changed) episode.RecordPreparedCommandReconsideration(actions.Actor);
                episode.StartPreparedCommandActions(actions.Actor, changed ? [] : actions.Actions);
            }
            preparedStarted = true;
        }
        while (requests.TryDequeue(out var request))
        {
            if (!headquarters.TryGetValue(request.Turn.Actor, out var h) || h.Turn != request.Turn ||
                request.Turn.Stop.IsCancellationRequested || !Active(request.Turn.Actor))
            { request.Reply.TrySetCanceled(); continue; }
            var turn = request.Turn;
            var current = Current;
            var view = current.View(turn.Actor);
            h.ToolCalls++;
            if (UpdateRequired(turn))
            {
                AcceptUpdate(turn);
                request.Reply.TrySetResult(new { ok = false, applied = false,
                    error = new { code = "mandatory_update", message = "Изменились обязательные вводные. Непереданные намерения сняты; пересмотрите решение.", help = "briefing" },
                    briefing = Brief(turn, view) });
                Report(h, "Пересмотр", false, "Получены новые обязательные вводные.");
                continue;
            }
            bool readyBefore = preparation?.IsReady(turn.Actor) == true;
            var result = tools.Invoke(new(current, turn.Actor, view, turn.Preparing, turn.Actions,
                preparation, turn.Window, PriorRequests(turn.Actor)), request.Name, request.Args);
            bool failed = result is TerraToolFailure;
            if (failed) h.ToolErrors++;
            // A successful draft edit itself changes the sender's acknowledged revision.
            if (preparation != null && turn.PreparationRevision != preparation.Revision(turn.Actor))
            {
                turn.PreparationRevision = preparation.Revision(turn.Actor);
            }
            request.Reply.TrySetResult(result);
            bool readyNow = preparation?.IsReady(turn.Actor) == true;
            if (readyBefore != readyNow)
                Report(h, readyNow ? "Готовность" : "Пересмотр", readyNow, "Изменилось подтверждение подготовки.");
            else if (Milestone(h.ToolCalls) || failed && Milestone(h.ToolErrors))
                Report(h, "Инструменты", readyNow, "Запрос обработан; результат доступен вызывающему участнику.");
        }
        foreach (var h in headquarters.Values.ToArray())
        {
            if (h.Turn is not { } turn || !turn.Response.IsCompleted) continue;
            if (!Active(turn.Actor))
            {
                turn.Completion.TrySetResult(new([], "Отряд расформирован", "{}"));
                Close(h);
                h.Active = false;
                Report(h, "Закрыт", false, "Участник больше не принимает решения.");
                continue;
            }
            if (turn.Response.IsFaulted || turn.Response.IsCanceled)
            {
                string message = turn.Response.Exception?.GetBaseException().Message ?? "Сеанс отменён.";
                h.Error = message;
                if (!turn.Preparing) episode.RecordCommandSessionError(turn.Actor, message);
                if (turn.Window != null) episode.CompleteCommandDecision(turn.Actor, turn.Window.Attempt, false);
                turn.Completion.TrySetException(new IOException(message));
                h.Turn = null;
                Report(h, "Ошибка", false, message);
                continue;
            }
            if (UpdateRequired(turn))
            {
                AcceptUpdate(turn);
                StartResponse(h, turn, Current.View(turn.Actor), "Обязательные вводные изменились до отправки. Пересмотрите намерения; они ещё не отправлены.");
                continue;
            }
            Reply reply;
            try
            {
                reply = JsonSerializer.Deserialize<Reply>(turn.Response.Result, TerraToolJson.Options)
                    ?? throw new JsonException("Terra вернула пустой ответ.");
                if (string.IsNullOrWhiteSpace(reply.Reason)) throw new JsonException("В ответе нет краткого результата.");
            }
            catch (JsonException error)
            {
                h.Error = error.Message;
                if (!turn.Preparing) episode.RecordCommandSessionError(turn.Actor, error.Message);
                if (turn.Window != null) episode.CompleteCommandDecision(turn.Actor, turn.Window.Attempt, false);
                turn.Completion.TrySetException(error);
                h.Turn = null;
                Report(h, "Ошибка", false, error.Message);
                continue;
            }
            if (turn.Preparing)
            {
                if (!prepared.TryGetValue(turn.Actor, out var previous))
                    prepared[turn.Actor] = previous = [];
                previous.AddRange(turn.Actions);
                if (responses != null && preparation!.IsReady(turn.Actor)) preparation.RecordPlan(turn.Actor, reply.Reason);
                if (turn.PlayerRevision > 0) preparedAcknowledgments[turn.Actor] = new(turn.PlayerRevision, reply.Reason);
            }
            else
            {
                var actions = new List<ActorAction>(turn.Actions);
                if (turn.PlayerRevision > 0) actions.Add(new() { PlayerAcknowledgment = new(turn.PlayerRevision, reply.Reason) });
                if (turn.Window != null) actions.Add(new() { CommandDecisionCompleted = new(turn.Window.Attempt,
                    PlayerRevision: turn.PlayerRevision, MandatoryRevision: turn.MandatoryRevision, WakePositions: turn.Window.Reasons.Select(r => r.Position).Distinct().ToArray()) });
                var accepted = new ProgramReply([.. actions], $"Terra · {reply.Reason}", "{}");
                if (episode.Scenario.Mode == DecisionMode.Interactive) h.Completed = accepted;
                turn.Completion.TrySetResult(accepted);
            }
            h.CompletedDecisions++;
            turn.Stop.Dispose();
            h.Turn = null;
            Report(h, turn.Preparing ? preparation!.IsReady(turn.Actor) ? "Готово" : "Подготовка" : "Ответ",
                !turn.Preparing || preparation!.IsReady(turn.Actor), reply.Reason);
        }
    }

    static bool Milestone(long count) => count > 0 && (count & (count - 1)) == 0;

    internal ValueTask<ProgramReply> Decide(string actor, ProgramCall call, CancellationToken token)
    {
        Pump();
        if (!headquarters.TryGetValue(actor, out var h) || !h.Active)
            return new(new ProgramReply([], "Отряд расформирован", call.Memory));
        if (h.Error != null) return ValueTask.FromException<ProgramReply>(new IOException(h.Error));
        if (h.Completed is { } completed) { h.Completed = null; return new(completed); }
        if (episode.Finished) return new(new ProgramReply([], "Бой завершён", call.Memory));
        if (h.Turn == null && episode.CommandDecisionDue(actor)) Begin(h, call.Input, false);
        if (h.Turn == null) return new(new ProgramReply([], "Штаб · ожидает событий", call.Memory));
        if (episode.Scenario.Mode == DecisionMode.Comparison)
            return new(h.Turn.Completion.Task.WaitAsync(token));
        return new(new ProgramReply([], "Штаб · Terra принимает решение", call.Memory));
    }
}
