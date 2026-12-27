using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using File = System.IO.File;

namespace Nrtk;

public partial class Battle : Control
{
    private Episode episode = null!;
    private string catalogJson = "";
    private string? report;
    private bool auto, saveRequested;
    private long? cutReturnUs;

    public override void _Ready()
    {
        try
        {
            string preset = "pass";
            string? map = null, player = null;
            bool comparison = false;
            string[] args = OS.GetCmdlineUserArgs();
            for (int i = 0; i < args.Length; i++)
                switch (args[i])
                {
                    case "--cut-return": cutReturnUs = 2_100_000; break;
                    case "--command": preset = "command"; break;
                    case "--comparison": comparison = true; break;
                    case "--player" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): player = args[++i]; break;
                    case "--mixed": preset = "mixed"; break;
                    case "--communications": preset = "communications"; break;
                    case "--map" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): map = args[++i]; break;
                    case "--auto": auto = true; break;
                    case "--report" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): report = args[++i]; break;
                    default: throw new ArgumentException($"Проверьте аргумент {args[i]}");
                }

            catalogJson = ReadResource("res://Scenario/catalog.json");
            var scenario = ReadPreset(preset);
            if (map != null) scenario = scenario with { Map = map };
            if (player != null) scenario = scenario with { PlayerSide = player };
            if (comparison) scenario = scenario with { Mode = DecisionMode.Comparison };
            episode = Episode.Load(catalogJson, Scenario.Write(scenario), cutReturnUs);
            if (DisplayServer.GetName() == "headless")
            {
                episode.RunToEnd();
                Finish();
                GetTree().Quit();
                return;
            }

            episode.Paused = !auto;
            if (auto) episode.Speed = 8;
            SetupWindow();
        }
        catch (Exception error)
        {
            Fail(error);
        }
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
        if (episode.Paused || episode.Finished) return;
        try
        {
            long previous = episode.NowUs;
            episode.Advance(delta, saveRequested);
            if (saveRequested && episode.CanSave) Save();
            if (previous != episode.NowUs) Refresh();
            if (episode.Finished) Finish();
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private const string SaveFile = "user://battle-v4.nrtk";

    private void Save()
    {
        saveRequested = !episode.CanSave;
        if (saveRequested)
        {
            SavePending();
            return;
        }
        try
        {
            episode.Save(ProjectSettings.GlobalizePath(SaveFile));
            Notify($"Бой сохранён   ·   {episode.NowUs / 1e6:0.######} с");
        }
        catch (Exception error)
        {
            Notify($"Не удалось сохранить бой. {LocalFile.Explain(error)}", true);
        }
    }

    private void SavePending() => Notify(episode.Paused
        ? "Сохранение ждёт продолжения боя. Нажмите «Продолжить»."
        : "Бой ещё не сохранён. Ждём завершения текущего цикла.");

    private void LoadBattle()
    {
        try
        {
            if (!Godot.FileAccess.FileExists(SaveFile))
            {
                bool legacy = Godot.FileAccess.FileExists("user://battle-v3.json") ||
                    Godot.FileAccess.FileExists("user://battle-v2.json") ||
                    Godot.FileAccess.FileExists("user://battle.json");
                Notify(legacy ? "Старый бой сохранён отдельно. Откройте его в той версии НРТК, где он был создан."
                    : "Сохранённого боя пока нет.", true);
                return;
            }
            Open(Episode.LoadSave(ProjectSettings.GlobalizePath(SaveFile)));
            Notify($"Бой загружен   ·   {episode.NowUs / 1e6:0.######} с");
        }
        catch (Exception error)
        {
            Notify($"Не удалось загрузить бой. {LocalFile.Explain(error)}", true);
        }
    }

    private void Finish()
    {
        foreach (var result in episode.Results.Where(r => episode.PlayerSide == null || r.Side == episode.PlayerSide))
            GD.Print($"{result.Side} — цель {(result.Achieved ? "выполнена" : "не выполнена")}. {result.Reason}");
        if (report != null)
        {
            var run = new
            {
                episode.NowUs, episode.Scenario.Map, episode.Scenario.Seed, episode.CutReturnUs,
                episode.Results, episode.Machines, episode.Events
            };
            var options = new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                Converters = { new JsonStringEnumConverter<FunctionKind>() }
            };
            using var stream = File.Create(report);
            JsonSerializer.Serialize(stream, run, options);
        }
        if (auto) GetTree().Quit();
    }

    private void Fail(Exception error)
    {
        SetProcess(false);
        string message = $"Ошибка прогона НРТК. {error.Message}";
        GD.PrintErr(message);
        if (!auto && DisplayServer.GetName() != "headless")
            OS.Alert(message, "НРТК");
        GetTree().Quit(1);
    }
}
