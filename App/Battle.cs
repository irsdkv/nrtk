using Godot;
using File = System.IO.File;

namespace Nrtk;

public partial class Battle : Control
{
    private Episode episode = null!;
    private string catalogJson = "";
    private string? report, summary;
    private bool auto, saveRequested, archiveView;
    private long? cutReturnUs;

    private readonly CancellationTokenSource lifetime = new();
    private Dictionary<string, LocalProgram> programs = [];
    private TerraGame? terraGame;
    internal PlanAccountActions? PlanUiActions { get; init; }
    private bool NeedsProgram => episode.NeedsProgram;
    private bool CommandConnectionFailed => terraGame?.Agents.Any(a => a.Error != null) == true;

    public override async void _Ready()
    {
        SetProcess(false);
        SetProcessInput(false);
        MouseFilter = MouseFilterEnum.Ignore;
        try
        {
            if (DisplayServer.GetName() != "headless")
            {
                GetWindow().SizeChanged += UpdateTextSampling;
                UpdateTextSampling();
            }
            var selected = new Dictionary<string, string>();
            string? preset = null, archive = null, terra = null;
            string? map = null, player = null;
            bool comparison = false;
            string[] args = OS.GetCmdlineUserArgs();
            for (int i = 0; i < args.Length; i++)
                switch (args[i])
                {
                    case "--cut-return": cutReturnUs = 2_100_000; break;
                    case "--agent" when i + 2 < args.Length && !args[i + 1].StartsWith("--") &&
                            !args[i + 2].StartsWith("--"):
                        if (!selected.TryAdd(args[i + 1], args[i + 2]))
                            throw new ArgumentException("Выберите одну программу для каждого актора.");
                        i += 2;
                        break;
                    case "--resume" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): archive = args[++i]; break;
                    case "--terra" when i + 1 < args.Length: terra = args[++i]; break;
                    case "--command": preset = "command"; break;
                    case "--campaign": preset = "campaign"; break;
                    case "--service": preset = "service"; break;
                    case "--comparison": comparison = true; break;
                    case "--player" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): player = args[++i]; break;
                    case "--mixed": preset = "mixed"; break;
                    case "--communications": preset = "communications"; break;
                    case "--map" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): map = args[++i]; break;
                    case "--auto": auto = true; break;
                    case "--summary" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): summary = args[++i]; break;
                    case "--report" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): report = args[++i]; break;
                    default: throw new ArgumentException($"Проверьте аргумент {args[i]}");
                }

            catalogJson = ReadResource("res://Scenario/catalog.json");
            if (args.Length == 0 && DisplayServer.GetName() != "headless")
            {
                GetWindow().MinSize = new(928, 608);
                MouseFilter = MouseFilterEnum.Stop;
                ShowHome();
                SetProcessInput(true);
                return;
            }
            if (terra != null)
            {
                if (archive != null || selected.Count != 0 || preset != null || map != null || cutReturnUs != null)
                    throw new ArgumentException("--terra запускает самостоятельный сценарий со встроенными операторами.");
                var pass = ReadPreset("pass");
                var side = player == null ? null : TeamPresentation.ResolvePlayerSide(player, pass.Goals.Select(g => g.Side));
                var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(catalogJson));
                var plan = TerraGame.Prepare(TerraGame.Preset(terra, catalog, pass, side), catalog);
                if (comparison || DisplayServer.GetName() == "headless") plan = plan with { Mode = DecisionMode.Comparison };
                Install(Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan)));
                var connected = await TerraGame.Connect(episode, lifetime.Token,
                    DisplayServer.GetName() == "headless"
                        ? new TerraHeadlessProgress(text => GD.Print(text), episode.PlayerSide) : null);
                if (!ReferenceEquals(episode, connected.Episode)) Install(connected.Episode);
                terraGame = connected;
            }
            else if (archive == null) await StartPreset(preset ?? "pass", map, player, comparison, selected);
            else
            {
                if (preset != null || map != null || player != null || comparison || cutReturnUs != null || selected.Count > 0)
                    throw new ArgumentException("Архив открывается со своими условиями и составом участников.");
                var loaded = Episode.LoadSave(archive);
                if (!loaded.Finished)
                {
                    loaded.Dispose();
                    throw new InvalidDataException("Для просмотра выберите архив завершённого боя.");
                }
                Install(loaded);
                archiveView = true;
            }
            if (DisplayServer.GetName() == "headless")
            {
                episode.RunToEnd();
                RequireProgress();
                Finish();
                GetTree().Quit();
                return;
            }

            episode.Paused = !auto;
            if (auto) episode.Speed = 8;
            MouseFilter = MouseFilterEnum.Stop;
            SetupWindow();
            if (episode.Finished) Finish();
            if (archiveView && !auto) Notify("Просмотр архива завершённого боя");
            SetProcessInput(true);
            SetProcess(true);
        }
        catch (Exception error)
        {
            if (!lifetime.IsCancellationRequested) Fail(error);
        }
    }

    private async Task StartPreset(string preset, string? map, string? player, bool comparison,
        Dictionary<string, string> selected)
    {
        var scenario = ReadPreset(preset);
        if (map != null) scenario = scenario with { Map = map };
        if (player != null) scenario = scenario with
        {
            PlayerSide = TeamPresentation.ResolvePlayerSide(player, scenario.Goals.Select(g => g.Side))
        };
        if (comparison) scenario = scenario with { Mode = DecisionMode.Comparison };
        foreach (string actor in selected.Keys)
            if (!scenario.Actors.Any(a => a.Actor == actor))
                throw new ArgumentException($"Нет актора «{actor}».");
        var token = lifetime.Token;
        for (int i = 0; i < scenario.Actors.Length; i++)
        {
            var actor = scenario.Actors[i];
            if (selected.TryGetValue(actor.Actor, out var path))
            {
                var (spec, digest) = await LocalProgram.ProbeAsync(path, actor.Role, token);
                scenario.Actors[i] = actor with
                {
                    Program = spec,
                    OpponentFileSha256 = scenario.PlayerSide != null && actor.Side != scenario.PlayerSide ? digest : null
                };
            }
        }
        var next = Episode.Load(catalogJson, Scenario.Write(scenario), cutReturnUs);
        try
        {
            var prepared = next.Finished ? [] :
                await LocalProgram.PrepareAsync(next.Scenario.Actors, selected, next.Cycle.Memory, token);
            token.ThrowIfCancellationRequested();
            Install(next, prepared);
        }
        catch
        {
            next.Dispose();
            throw;
        }
    }

    private void Install(Episode next, Dictionary<string, LocalProgram>? prepared = null)
    {
        if (prepared != null)
            foreach (var (actor, program) in prepared)
                next.Bind(actor, program);
        episode?.Dispose();
        DisposePrograms(notify: true);
        episode = next;
        previousDefense = null;
        reserveSelections.Clear();
        archiveView = false;
        programs = prepared ?? [];
        saveRequested = false;
        ShowSaveStatus();
    }

    private bool DisposePrograms(bool notify = false)
    {
        terraGame?.Dispose();
        terraGame = null;
        bool failed = false;
        foreach (var program in programs.Values)
        {
            program.Dispose();
            failed |= program.StopFailed;
        }
        programs.Clear();
        // On replacement, show the warning after the new map clears old notices.
        if (failed && notify && !auto && DisplayServer.GetName() != "headless")
            Callable.From(() => Notify(LocalProgram.StopWarning, true)).CallDeferred();
        return failed;
    }

    private void UpdateTextSampling()
    {
        var window = GetWindow();
        var scale = window.GetStretchTransform().Scale;
        // Render fractional enlargements from sharper glyphs. Zero restores automatic sampling.
        float sampling = Math.Min(scale.X, scale.Y) is > 1 and < 2 ? 2 : 0;
        if (window.OversamplingOverride != sampling) window.OversamplingOverride = sampling;
    }

    public override void _ExitTree()
    {
        if (DisplayServer.GetName() != "headless")
        {
            var window = GetWindow();
            window.SizeChanged -= UpdateTextSampling;
            window.OversamplingOverride = 0;
        }
        lifetime.Cancel();
        mapModels.Dispose();
        episode?.Dispose();
        DisposePrograms();
        lifetime.Dispose();
    }

    private void RequireProgress()
    {
        if (!episode.Cycle.TechnicalPause) return;
        var failed = episode.Cycle.Status.FirstOrDefault(s => s.Error != null);
        if (failed != null)
            throw new InvalidOperationException($"Техническая пауза · {failed.Id.Actor} · {failed.Error}");
    }

    internal static Scenario ReadPreset(string preset) =>
        Scenario.Read<Scenario>(ReadResource($"res://Scenario/{preset}.json"));

    private static string ReadResource(string path)
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
        if (file == null) throw new IOException($"Не удалось открыть {path} ({Godot.FileAccess.GetOpenError()})");
        return file.GetAsText();
    }

    public override void _Process(double delta)
    {
        try
        {
            UpdateSession();
            updateMailBoundary?.Invoke();
            if (episode.Finished || NeedsProgram || episode.Paused && !episode.Cycle.Waiting)
            {
                RefreshPendingBattleResearchFeed();
                return;
            }
            int count = episode.Events.Count;
            long previous = episode.NowUs;
            bool recovering = episode.Cycle.TechnicalPause;
            ulong started = Time.GetTicksUsec();
            episode.Advance(delta, saveRequested || updateMailBoundary != null,
                () => Time.GetTicksUsec() - started >= 12_000);
            updateMailBoundary?.Invoke();
            if (auto) RequireProgress();
            if (saveRequested && episode.CanSave) Save();
            else if (saveRequested && !recovering && episode.Cycle.TechnicalPause) SavePending();
            if (previous != episode.NowUs || count != episode.Events.Count) Refresh();
            else RefreshPendingBattleResearchFeed();
            if (episode.Finished) Finish();
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private const string SaveFile = "user://battle-v6.nrtk";

    private readonly record struct BattlePosition(string Time, string Role, string Map)
    {
        public string Detail => $"{Time} · {Role}\n{Map}";
    }

    private BattlePosition CurrentPosition => new(HudClock(episode.NowUs),
        TeamPresentation.PlayerRole(episode.PlayerSide), episode.Terrain.Name);

    // Only a completed write or a successful load identifies the personal slot.
    private BattlePosition? savedPosition;
    private Label? saveStatus;

    private void ConfirmSavePosition()
    {
        savedPosition = CurrentPosition;
        ShowSaveStatus();
    }

    private const string LastSaveCaption = "F9 · при последней проверке";

    private void ShowSaveStatus(bool failed = false)
    {
        if (saveStatus == null) return;
        string? progress = failed ? "Ошибка записи" : saveRequested ? "Запись ожидается" : null;
        string? file = savedPosition is { } saved ? $"{LastSaveCaption}\n{saved.Time}" : null;
        saveStatus.Text = archiveView ? "Просмотр архива" :
            progress != null ? progress + (file == null ? "" : $"\n{file}") :
            file ?? "F5 · Сохранить    F9 · Загрузить";
    }

    private void Save()
    {
        if (archiveView)
        {
            Notify("Просмотр завершённого боя. Личное сохранение не изменено.");
            return;
        }
        saveRequested = !episode.CanSave;
        if (saveRequested)
        {
            SavePending();
            return;
        }
        try
        {
            DrawArchiveNotice("Сохраняем и проверяем бой… Это может занять время.");
            episode.Save(ProjectSettings.GlobalizePath(SaveFile));
            ConfirmSavePosition();
            Notify($"Бой сохранён · {savedPosition?.Time}");
        }
        catch (Exception error)
        {
            ShowSaveStatus(failed: true);
            Notify($"Не удалось сохранить бой. {LocalFile.Explain(error)}", true);
        }
    }

    private void SavePending()
    {
        ShowSaveStatus();
        Notify(PendingSaveHint());
    }

    private string PendingSaveHint()
    {
        if (home?.Visible == true || workshop?.Visible == true)
            return episode.Cycle.TechnicalPause
                ? "Вернитесь в бой и откройте «Сеанс»."
                : "Вернитесь в бой и нажмите «Продолжить».";
        return episode.Cycle.TechnicalPause
            ? "Запись ждёт восстановления программ. Откройте «Сеанс»."
            : episode.Paused ? "Чтобы завершить запись, нажмите «Продолжить»."
            : "Запись после завершения цикла или боя.\nДождитесь сообщения «Бой сохранён».";
    }

    private string? MissingSave()
    {
        if (Godot.FileAccess.FileExists(SaveFile)) return null;
        if (saveRequested) return PendingSaveHint();
        string[] legacy = ["user://battle-v5.nrtk", "user://battle-v4.nrtk", "user://battle-v3.json",
            "user://battle-v2.json", "user://battle.json"];
        return legacy.Any(path => path != SaveFile && Godot.FileAccess.FileExists(path))
            ? "Откройте старый бой в той версии НРТК, где он создан."
            : archiveView ? "Личного сохранения нет." : "Сохраните бой на карте клавишей F5.";
    }

    private void ForgetSavePosition(string? missing)
    {
        savedPosition = null;
        ShowSaveStatus();
        home?.ShowSave(missing, null);
    }

    private void DrawArchiveNotice(string text)
    {
        // A queued label redraw would only run after the synchronous archive operation.
        var item = RenderingServer.CanvasItemCreate();
        try
        {
            RenderingServer.CanvasItemSetParent(item, GetCanvasItem());
            RenderingServer.CanvasItemSetZIndex(item, 1);
            var canvas = new Rect2(Vector2.Zero, Size);
            var panel = new Rect2(canvas.GetCenter() - new Vector2(380, 40), new Vector2(760, 80));
            RenderingServer.CanvasItemAddRect(item, canvas.Grow(1), new Color(AtlasUi.Ink, .7f));
            RenderingServer.CanvasItemAddRect(item, panel, AtlasUi.Paper);
            AtlasUi.Bold.DrawString(item, panel.Position + new Vector2(0, 47), text,
                HorizontalAlignment.Center, panel.Size.X, 18, AtlasUi.Ink);
            RenderingServer.ForceDraw(swapBuffers: true);
        }
        finally { RenderingServer.FreeRid(item); }
    }

    private void LoadBattle()
    {
        if (MissingSave() is { } reason)
        {
            ForgetSavePosition(reason);
            ExplainNavigation(reason);
            return;
        }
        ConfirmReplacement(() =>
        {
            ForgetSavePosition(null);
            try
            {
                DrawArchiveNotice("Загружаем бой и журнал… Это может занять несколько секунд.");
                if (!Open(Episode.LoadSave(ProjectSettings.GlobalizePath(SaveFile)))) return;
                ConfirmSavePosition();
                string next = episode.Finished ? "Бой завершён. Нажмите «К итогам»." :
                    NeedsProgram ? "Откройте «Сеанс» и подтвердите переподключение программ. Бой на паузе." :
                    $"Пауза. Нажмите «{play.Text}».";
                Notify($"Бой загружен · {savedPosition?.Time}\n{next}");
            }
            catch (Exception error)
            {
                string detail = error is InvalidDataException or System.Text.Json.JsonException
                    ? "Сохранение повреждено или несовместимо. Проверьте версию НРТК."
                    : LocalFile.Explain(error);
                ExplainNavigation($"Не удалось загрузить бой. {detail}");
            }
        }, Replacement.Load);
    }

    private Stream ReportFile(string path) =>
        archiveView ? File.Open(path, FileMode.CreateNew, System.IO.FileAccess.Write) : File.Create(path);

    // Manual interventions can settle the objective while the simulation is paused.
    private void FinishAfterIntervention()
    {
        if (!episode.Finished) return;
        try
        {
            if (saveRequested) Save();
            Finish();
        }
        catch (Exception error) { Fail(error); }
    }

    private void Finish()
    {
        DisposePrograms(notify: true);
        foreach (var result in episode.Results.Where(r => episode.PlayerSide == null || r.Side == episode.PlayerSide))
            GD.Print($"{TeamPresentation.Name(result.Side)} — цель {(result.Achieved ? "выполнена" : "не выполнена")}. {result.Reason}");
        if (summary != null)
        {
            using var stream = ReportFile(summary);
            episode.WriteSummary(stream);
        }
        if (report != null)
        {
            using var stream = ReportFile(report);
            episode.WriteReport(stream);
        }
        if (archiveView) report = summary = null;
        if (auto) GetTree().Quit();
    }

    private void Fail(Exception error)
    {
        SetProcess(false);
        string message = episode?.PlayerSide == null ? $"Ошибка прогона НРТК. {error.Message}" :
            "Прогон НРТК прерван. Проверьте сеанс и подключение программ.";
        GD.PrintErr(message);
        if (!auto && DisplayServer.GetName() != "headless")
            OS.Alert(message, "НРТК");
        GetTree().Quit(1);
    }
}
