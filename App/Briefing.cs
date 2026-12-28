using Godot;

namespace Nrtk;

public partial class Battle
{
    private Button instructions = null!;
    private ColorRect? sheet;

    // Both session controls and personal instructions hold the open decision.
    // Only an explicit resume on the map releases the user's pause.
    private void ShowSheet(string title)
    {
        episode.Paused = true;
        foreach (var control in GetChildren().OfType<Control>()) control.Hide();
        sheet = new ColorRect { Name = "Sheet", Color = new("fbfaf6"), Size = new(1160, 760) };
        AddChild(sheet);
        Put(new ColorRect { Color = Ink }, 0, 0, 1160, 76);
        CaptionAt(title, 24, 17, 730, 42, Colors.White, 22);
        CaptionAt($"{(episode.Finished ? "Завершён" : "Пауза")}   ·   {At(episode.NowUs)}", 766, 17, 210, 42, Mint, 17);
        SheetButton("К карте  ›", 987, 18, 150, CloseSheet);
    }

    private void RemoveSheet()
    {
        RemoveChild(sheet!);
        sheet!.QueueFree();
        sheet = null;
    }

    private void CloseSheet()
    {
        RemoveSheet();
        Refresh();
        ReturnToMap();
    }

    private T Put<T>(T control, int x, int y, int width, int height) where T : Control
    {
        sheet!.AddChild(control);
        control.Position = new(x, y);
        control.Size = new(width, height);
        return control;
    }

    private Label CaptionAt(string text, int x, int y, int width, int height, Color color, int size = 16)
    {
        var label = Put(new Label
        {
            Text = text, ClipText = true, VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        }, x, y, width, height);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        if (size >= 17) label.AddThemeFontOverride("font", bold);
        return label;
    }

    private Button SheetButton(string text, int x, int y, int width, Action? action = null)
    {
        var button = Put(new Button { Text = text }, x, y, width, 40);
        button.AddThemeFontOverride("font", bold);
        button.AddThemeFontSizeOverride("font_size", 16);
        if (action != null) button.Pressed += action;
        Paint(button, Teal, Colors.White);
        return button;
    }

    private static string Author(TextAuthor author) => author switch
    {
        TextAuthor.Scenario => "сценарий", TextAuthor.Player => "игрок", _ => "исследователь"
    };

    private void ShowBriefing()
    {
        if (view is not { } actor || perspectives[role] is not { } profile) return;
        var brief = actor.Brief;
        var program = profile.Program;
        bool writable = !episode.Finished && program.AcceptsText;
        ShowSheet($"Вводные   /   {actor.Actor}   ·   {profile.Side}");
        Put(new ColorRect { Color = new("edf1ec") }, 0, 76, 476, 684);
        CaptionAt("Сведения актора", 26, 90, 420, 38, Teal, 20);
        var info = Put(new RichTextLabel
        {
            Name = "ActorInfo", SelectionEnabled = true, AutowrapMode = TextServer.AutowrapMode.WordSmart
        }, 26, 140, 430, 596);
        info.AddThemeFontSizeOverride("normal_font_size", 16);
        info.AddThemeColorOverride("default_color", Ink);
        StyleTextSelection(info);
        info.AddThemeConstantOverride("line_separation", 4);
        WriteInfo(info, actor, program);

        const int x = 504, width = 630;
        var charterTitle = CaptionAt("", x, 90, width, 38, Ink, 18);
        var charter = Editor("Charter", 137, brief.Charter.Text);
        var apply = SheetButton("Изменить устав", x, 278, 189);
        CaptionAt(program == ProgramSpec.Reference
            ? "Примеры фраз внизу списка слева"
            : "Постоянная инструкция только этому актору", 708, 271, 426, 53, Muted);

        var directiveTitle = CaptionAt("", x, 341, width, 38, Ink, 18);
        var directive = Editor("Directive", 387, brief.Directive?.Text ?? "");
        var tasks = brief.Tasks.Where(t => t.State == TaskState.Active).ToArray();
        var binding = Put(new OptionButton
        {
            Name = "TaskBinding", FitToLongestItem = false, ClipText = true
        }, x, 529, width, 38);
        binding.AddItem("Без привязки к задаче");
        foreach (var task in tasks) binding.AddItem($"{task.Id}   /   {task.Text.ReplaceLineEndings(" ")}");
        binding.Select(1 + Array.FindIndex(tasks, t => t.Id == brief.Directive?.TaskId));
        Paint(binding, Ink, Colors.White);
        var give = SheetButton("Дать указание", x, 581, 189);
        var clear = SheetButton("Снять", 705, 581, 112);
        var status = CaptionAt("", x, 634, width, 52, Teal, 17);
        apply.Pressed += () => Change(() => episode.SetCharter(actor.Actor, charter.Text), "Устав изменён");
        give.Pressed += () =>
        {
            string? id = binding.Selected == 0 ? null : tasks[binding.Selected - 1].Id;
            Change(() => episode.SetDirective(actor.Actor, new(directive.Text, id)), "Указание принято");
        };
        clear.Pressed += () =>
        {
            if (!Change(() => episode.SetDirective(actor.Actor, null), "Указание снято")) return;
            directive.Text = "";
            binding.Select(0);
        };
        Paint(clear, new("e0ebe5"), Ink);
        apply.Disabled = give.Disabled = binding.Disabled = !writable;
        CaptionAt("Агент увидит правку при следующем решении. Принятые команды продолжают действовать.",
            x, 689, width, 57, Muted);
        Update(brief);
        status.Text = episode.Finished ? "Бой завершён. Доступен только просмотр."
            : !writable ? "Программа не принимает текст."
            : "Примените каждую правку отдельно до возврата к карте.";

        TextEdit Editor(string name, int y, string text)
        {
            var edit = Put(new TextEdit
            {
                Name = name, Text = text, Editable = writable, WrapMode = TextEdit.LineWrappingMode.Boundary
            }, x, y, width, 128);
            var box = new StyleBoxFlat { BgColor = Colors.White, BorderColor = Rule };
            box.SetBorderWidthAll(1);
            box.SetCornerRadiusAll(6);
            box.SetContentMarginAll(10);
            edit.AddThemeStyleboxOverride("normal", box);
            edit.AddThemeStyleboxOverride("read_only", box);
            edit.AddThemeColorOverride("font_color", Ink);
            edit.AddThemeColorOverride("font_readonly_color", Muted);
            StyleTextSelection(edit);
            edit.AddThemeColorOverride("caret_color", Teal);
            edit.AddThemeFontSizeOverride("font_size", 17);
            return edit;
        }

        void Update(ActorBrief current)
        {
            charterTitle.Text = $"Личный устав   ·   №{current.Charter.Revision}   /   {Author(current.Charter.Author)}   /   {At(current.Charter.ChangedUs)}";
            directiveTitle.Text = "Временное указание   ·   " + (current.Directive is { } active
                ? $"№{current.DirectiveRevision}   /   {Author(active.Author)}   /   {At(active.ChangedUs)}"
                : "нет");
            clear.Disabled = !writable || current.Directive == null;
        }

        bool Change(Action action, string message)
        {
            try
            {
                action();
                Update(episode.View(actor.Actor).Brief);
                status.AddThemeColorOverride("font_color", Teal);
                status.Text = $"{message}   ·   {At(episode.NowUs)}";
                return true;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                status.AddThemeColorOverride("font_color", Red);
                status.Text = error.Message;
                return false;
            }
        }
    }

    private void WriteInfo(RichTextLabel info, ActorView actor, ProgramSpec program)
    {
        void Heading(string text)
        {
            info.PushFont(bold);
            info.PushColor(Teal);
            info.AddText($"\n{text}\n");
            info.Pop();
            info.Pop();
        }

        var brief = actor.Brief;
        info.AddText($"{Organization.RoleName(brief.Role)} · {(brief.Human ? "человек" : "автоматика")}\n");
        if (brief.Division.Length > 0) info.AddText($"Подразделение · {brief.Division}\n");
        if (brief.Superior != null) info.AddText($"Руководитель · {brief.Superior}\n");
        if (brief.InitialInfo.Length > 0) info.AddText(brief.InitialInfo + "\n");
        Heading("Задачи");
        if (brief.Tasks.IsEmpty) info.AddText("Нет известных задач\n");
        foreach (var task in brief.Tasks) info.AddText(TaskDescription(task) + "\n");
        Heading("Известные назначения");
        if (actor.Controls.IsEmpty) info.AddText("Нет сведений\n");
        foreach (var item in actor.Controls)
            info.AddText($"{item.Vehicle} · {AssignmentText(item.Function, item.Number, item.Actor)}\n");
        Heading("Права");
        if (actor.Permissions.IsEmpty) info.AddText("Нет сведений\n");
        foreach (var permission in actor.Permissions)
        {
            var k = permission.Key;
            var scope = k.Function is { } function ? FunctionProfile.Label(function) : k.Scope;
            info.AddText($"{k.Actor} · {Permission.Label(k.Kind)} · {k.Endpoint}" +
                (scope == null ? "" : $" / {scope}") + (permission.Allowed ? " · да" : " · нет") +
                $" · №{permission.Revision}" + (actor.Administered.Contains(k) ? " · можно изменить" : "") + "\n");
        }
        Heading("Адреса");
        if (actor.Addresses.IsEmpty) info.AddText("Нет известных адресов\n");
        foreach (var address in actor.Addresses)
            info.AddText($"{address.Address}" + (address.Group ? " · группа" : "") + (address.CanSend ? "" : " · нет отправки") + "\n");
        Heading($"Программа · {program.Id} / {program.Version}");
        if (program == ProgramSpec.Reference)
            info.AddText("Примеры фраз, по одной на строку\nЖди\nДействуй\nЖди задачи\nК точке 45 82\nК отметке\n" +
                "Без воздействия\nВоздействуй\nПоручи Альфа\nОтмени поручение\nДоложи Штаб\nЗапроси Склад\n" +
                "Передай движение Атлас / Альфа\nПодставьте доступные имена и адреса.");
    }
}
