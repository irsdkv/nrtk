using System.Security.Cryptography;

namespace Nrtk;

internal sealed class TerraGame : IDisposable
{
    public static readonly ProgramSpec Spec = new("codex-terra", "1", External: true, InitialMemory: "{}");
    sealed record Headquarters(ITerraSession Session, TerraCommander Program);
    readonly Episode episode;
    readonly Func<ITerraSession> createSession;
    readonly Dictionary<string, Headquarters> headquarters = [];
    bool disposed;

    TerraGame(Episode episode, Func<ITerraSession> createSession)
    {
        this.episode = episode;
        this.createSession = createSession;
    }

    static string Digest(string executable)
    {
        using var stream = File.OpenRead(executable);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static Scenario Preset(string mode, Catalog catalog, Scenario pass, string? player) => mode switch
    {
        "grove" => PreparedBattles.Grove(pass, catalog, player),
        "position" => CompetitiveMatches.Position(pass, catalog, player),
        "flag" => CompetitiveMatches.Flag(pass, catalog, player),
        "elimination" => CompetitiveMatches.Elimination(pass, catalog, player),
        "endurance" => PreparedEndurance.Create(pass, catalog, player),
        _ => throw new ArgumentException("Для --terra выберите grove, position, flag, elimination или endurance.")
    };

    public static Scenario Prepare(Scenario plan, Catalog catalog)
    {
        string? digest = plan.PlayerSide == null ? null : Digest(CodexSession.Executable());
        plan = plan.ExplicitNetwork(catalog.Builds);
        var nodes = plan.Terminals.ToArray();
        var actors = plan.Actors.Select(a => a with { Program = ProgramSpec.Reference, OpponentFileSha256 = null }).ToList();
        var rights = plan.Permissions.ToList();
        var reserves = plan.Stock.Where(s => s.Kind == StockKind.Equipment).Select(s => s.Id).ToHashSet();
        foreach (var team in plan.Actors.GroupBy(a => a.Side))
        {
            string name = $"Штаб {TeamNames.Genitive(team.Key).ToLowerInvariant()}";
            var lead = team.FirstOrDefault(a => a.Superior == null) ?? team.First();
            int index = Array.FindIndex(nodes, n => n.Addresses?.Contains(lead.Actor) == true);
            if (index < 0) throw new InvalidDataException($"Нужен терминал связи для {lead.Actor}.");
            var hub = nodes[index];
            nodes[index] = hub with { Addresses = [.. hub.Addresses!, name] };
            var targets = team.Where(a => a.CanDrive && a.ReceiveMail && a.Vehicle.Length > 0).ToArray();
            if (targets.Length == 0) throw new InvalidDataException("Штабу нужны операторы с личными адресами.");
            // Select an actual, initially fielded observation source. Division labels
            // are presentation; onboard air scouts are eligible in Endurance too.
            bool Observes(ActorProfile actor)
            {
                if (actor.Vehicle.Length == 0 || reserves.Contains(actor.Vehicle) ||
                    !actor.Feeds.Any(f => f.Source == actor.Vehicle && f.Live) ||
                    !plan.Functions.Any(f => f.Vehicle == actor.Vehicle && f.Function == FunctionKind.Camera && f.Actor == actor.Actor))
                    return false;
                var placement = plan.Vehicles.Single(v => v.Vehicle == actor.Vehicle);
                var build = catalog.Get(placement.BuildId, placement.Version);
                return build.Design.Providers(FunctionKind.Camera).Any(p => build.Design.Installed(p.Id));
            }
            var scout = team.Where(Observes).OrderByDescending(a => a.Role == ActorRole.Observer)
                .ThenByDescending(a => a.Flight != null).ThenBy(a => a.CanUsePayload).FirstOrDefault();
            if (scout != null)
            {
                int reporter = actors.FindIndex(a => a.Actor == scout.Actor);
                var original = actors[reporter];
                actors[reporter] = original with
                {
                    Addresses = [.. original.Addresses, new(name)],
                    Charter = original.Charter + $"; Доложи {name}"
                };
            }
            actors.Add(new(team.Key, name, "", default, false, false, 15_000_000, false)
            {
                Role = ActorRole.Commander, ReceivePublicObjective = true, Program = Spec,
                OpponentFileSha256 = plan.PlayerSide != null && team.Key != plan.PlayerSide ? digest : null,
                Addresses = [.. targets.Select(a => new MailAddress(a.Actor))],
                Feeds = [.. team.Where(a => a.Vehicle.Length > 0).DistinctBy(a => a.Vehicle).Select(a => new Feed(a.Vehicle, Live: a == scout))],
                InitialInfo = "Terra medium · задачи своим операторам через игровую связь. Машинами управляют встроенные программы."
            });
            foreach (var target in targets) rights.Add(new(new(name, PermissionKind.AssignTask, target.Actor)));
        }
        return plan with { Actors = [.. actors], Permissions = [.. rights], Terminals = nodes };
    }

    public static Task<TerraGame> Connect(Episode episode, CancellationToken token)
    {
        string exe = CodexSession.Executable(), digest = Digest(exe);
        return Connect(episode, digest, () =>
        {
            if (Digest(exe) != digest)
                throw new InvalidDataException("Версия Codex CLI изменилась. Верните исходный файл для продолжения боя.");
            return new CodexSession(exe);
        }, token);
    }

    // The same lifecycle is exercised offline with deterministic sessions.
    internal static async Task<TerraGame> Connect(Episode episode, string digest,
        Func<ITerraSession> createSession, CancellationToken token)
    {
        var plan = episode.Scenario;
        var commanders = plan.Actors.Where(a => a.Program == Spec).ToArray();
        if (commanders.Length != 2 || commanders[0].Side == commanders[1].Side ||
            commanders.Any(c => !episode.CanBind(c.Actor) || c.Role != ActorRole.Commander ||
                c.OpponentFileSha256 != null && c.OpponentFileSha256 != digest))
            throw new InvalidDataException("Проверьте состав штабов и версию Codex CLI для сохранённого боя.");
        var game = new TerraGame(episode, createSession);
        try
        {
            foreach (var c in commanders)
            {
                var session = createSession();
                game.headquarters.Add(c.Actor, new(session, new TerraCommander(session.Decide, digest, plan, c)));
            }
            await Task.WhenAll(game.headquarters.Values.Select(h => h.Session.Start(token)));
            token.ThrowIfCancellationRequested();
            foreach (var (actor, h) in game.headquarters) episode.Bind(actor, h.Program);
            return game;
        }
        catch { game.Dispose(); throw; }
    }

    public bool CanReconnect(string actor) => !disposed && !episode.Finished && !episode.TechnicallyStopped &&
        headquarters.ContainsKey(actor) && episode.Cycle.TechnicalPause &&
        episode.Cycle.Status.Any(s => s.Id.Actor == actor && !s.Ready && s.Error != null);

    public async Task Reconnect(string actor, CancellationToken token)
    {
        if (!CanReconnect(actor)) throw new InvalidOperationException("Переподключение этого штаба недоступно.");
        var cycle = episode.Cycle;
        var previous = headquarters[actor];
        var next = createSession();
        try
        {
            await next.Start(token);
            token.ThrowIfCancellationRequested();
            if (episode.Cycle != cycle || !CanReconnect(actor))
                throw new OperationCanceledException("Вызов штаба уже изменился.");
            previous.Program.Reconnect(next.Decide);
            headquarters[actor] = new(next, previous.Program);
        }
        catch { next.Dispose(); throw; }
        previous.Session.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var h in headquarters.Values) h.Session.Dispose();
        headquarters.Clear();
    }
}
