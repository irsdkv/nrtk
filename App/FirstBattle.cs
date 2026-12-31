using Godot;
using static Nrtk.AtlasUi;

namespace Nrtk;

internal partial class FirstBattle : Control
{
    private static readonly string[] TeamKeys = ["Север", "Юг"];
    private static readonly string[] RoleNames = [.. TeamKeys.Select(TeamPresentation.Name), "Исследователь"];
    private readonly Button[] roles = new Button[3];
    private Button launch = null!;
    private Label objective = null!, explanation = null!, note = null!, map = null!;
    private Entry first = null!, second = null!, file = null!;
    private AtlasReturn? sessionReturn;
    private Scenario opening = null!;
    public string? Side { get; private set; }

    public void Build(Action<AtlasPage> go, Action start, Action exercise, Action load, Scenario plan)
    {
        opening = plan;
        Name = "FirstBattle";
        Size = new(1160, 760);
        Place(this, new ColorRect { Color = Paper }, 0, 0, 1160, 760);
        map = Text("", 14, new("d0ded2"));
        Place(this, Header(AtlasPage.Home, go, null, map), 0, 0, 1160, 64);
        Place(this, Art("hero"), 0, 64, 1160, 534);
        Place(this, Text($"КОМАНДНЫЙ БОЙ    /    ДО {plan.DurationUs / 60_000_000} МИН", 14, Deep, true), 43, 94, 440, 34);
        Place(this, Heading("Три рощи", 56), 43, 122, 440, 76);
        objective = Paragraph(this, 43, 208, 440, 78, 18, Ink);
        objective.Name = "HomeObjective";
        int OnField(string team) => plan.Vehicles.Count(v => v.Side == team && !plan.Stock.Any(s => s.Kind == StockKind.Equipment && s.Id == v.Vehicle));
        int Reserve(string team) => plan.Vehicles.Count(v => v.Side == team && plan.Stock.Any(s => s.Kind == StockKind.Equipment && s.Id == v.Vehicle));
        string roster = $"На старте {OnField(TeamKeys[0])} на {OnField(TeamKeys[1])} · в резерве " +
            (Reserve(TeamKeys[0]) == Reserve(TeamKeys[1]) ? $"ещё по {Reserve(TeamKeys[0])}" : $"{Reserve(TeamKeys[0])} и {Reserve(TeamKeys[1])}");
        Place(this, Text(roster, 15, Deep, true), 43, 290, 440, 25).Name = "HomeRoster";
        Place(this, new ColorRect { Color = Rule }, 43, 317, 440, 1);
        Place(this, Text("За кого вы играете?", 17, Ink, true), 43, 328, 440, 34);
        var group = new ButtonGroup();
        for (int i = 0; i < roles.Length; i++)
        {
            int index = i;
            var role = ActionButton(RoleNames[i], () => Choose(index));
            role.Name = $"Role{index}";
            role.AccessibilityName = RoleNames[i];
            role.ToggleMode = true;
            role.ButtonGroup = group;
            role.ButtonPressed = i == 0;
            roles[i] = Place(this, role, 43 + i * 135, 365, i == 2 ? 170 : 130, 40);
        }

        explanation = Paragraph(this, 43, 413, 440, 72, 16, Deep);
        launch = Place(this, ActionButton("", start, AtlasAction.Primary), 43, 499, 440, 50);
        launch.Name = "LaunchFirst";
        launch.AddThemeFontSizeOverride("font_size", 17);
        launch.Alignment = HorizontalAlignment.Left;
        Place(launch, Text("→", 24, White), 398, 0, 32, 50);
        note = Paragraph(this, 43, 550, 460, 23, 14, Muted);
        note.AddThemeConstantOverride("line_spacing", 1);
        note.MouseFilter = MouseFilterEnum.Pass;
        note.ClipText = true;
        note.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var shortExercise = Place(this, ActionButton("Короткое упражнение · 1 мин   →", exercise, AtlasAction.Link), 43, 574, 440, 23);
        shortExercise.Name = "ShortExercise";
        shortExercise.Alignment = HorizontalAlignment.Left;
        shortExercise.AddThemeFontSizeOverride("font_size", 14);
        shortExercise.TooltipText = "Отдельное упражнение с «Атласом» и «Вегой». Движение, орудие и заряд для цели.";

        Place(this, new ColorRect { Color = Rule }, 0, 598, 1160, 1);
        for (int i = 0; i < 2; i++)
            Place(this, new ColorRect { Color = Rule }, 393 + i * 374, 620, 1, 118);
        first = Link("Entry0", "stamp-map", () => go(sessionReturn?.Destination ?? AtlasPage.Modes));
        second = Link("Entry1", "stamp-catalog", () => go(sessionReturn == null ? AtlasPage.Setup : AtlasPage.Modes));
        file = Link("Entry2", "stamp-save", load);
        file.Button.AddThemeStyleboxOverride("disabled", file.Button.GetThemeStylebox("normal"));
        Choose(0);
    }

    private static Label Paragraph(Control parent, int x, int y, int w, int h, int size, Color color)
    {
        var text = Text("", size, color);
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.AddThemeConstantOverride("line_spacing", 3);
        return Place(parent, text, x, y, w, h);
    }

    private sealed record Entry(Button Button, Label Title, Label Detail)
    {
        public void Set(string title, string detail, bool threeLines = false)
        {
            Button.AccessibilityName = title;
            Title.Text = Button.Disabled ? title : title + "  ›";
            Title.Position = new(103, threeLines ? 10 : 20);
            Detail.Position = new(103, threeLines ? 42 : 52);
            Detail.Size = new(257, threeLines ? 66 : 48);
            Detail.AutowrapMode = threeLines ? TextServer.AutowrapMode.Off : TextServer.AutowrapMode.WordSmart;
            Detail.Text = detail;
        }
    }

    private Entry Link(string name, string art, Action action)
    {
        var button = Place(this, ActionButton("", action, AtlasAction.Link), 22, 620, 370, 118);
        button.Name = name;
        Place(button, Art(art), 12, 19, 80, 80);
        var heading = Place(button, Text("", 18, Ink, true), 103, 20, 257, 30);
        var caption = Paragraph(button, 103, 52, 257, 48, 15, Muted);
        caption.AddThemeConstantOverride("line_spacing", 1);
        caption.ClipText = true;
        caption.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        return new(button, heading, caption);
    }

    private void Choose(int index)
    {
        Side = index == 2 ? null : TeamKeys[index];
        for (int i = 0; i < roles.Length; i++)
        {
            roles[i].Text = (i == index ? "✓  " : "") +
                (i == 2 ? RoleNames[i] : TeamPresentation.For(TeamKeys[i]).Caption);
            Paint(roles[i], i == index ? AtlasAction.Selected : AtlasAction.Choice);
            if (i < TeamKeys.Length)
            {
                var tint = TeamSymbols.Color(TeamKeys[i]);
                roles[i].AddThemeColorOverride("font_color", tint);
                roles[i].AddThemeColorOverride("font_hover_color", tint);
                roles[i].AddThemeColorOverride("font_pressed_color", tint);
                roles[i].TooltipText = i == 0 ? "Красные · круг" : "Синие · шестиугольник";
                roles[i].AccessibilityDescription = roles[i].TooltipText;
            }
        }
        int hold = opening.Contest!.CaptureSeconds;
        long minutes = opening.DurationUs / 60_000_000;
        var attack = opening.Goals.First(g => g.Side == opening.EndWhen);
        var candidates = opening.Vehicles.Where(v => v.Side == attack.Side &&
            (attack.Vehicles == null || attack.Vehicles.Contains(v.Vehicle))).ToArray();
        string? firstMachine = candidates.FirstOrDefault(v => !opening.Stock.Any(s =>
            s.Kind == StockKind.Equipment && s.Id == v.Vehicle))?.Vehicle ?? candidates.FirstOrDefault()?.Vehicle;
        string capture = firstMachine == null ? "Назначьте машину для захвата в подготовке."
            : "Введите в круг машину захвата" + (candidates.Length > 1 ? ", например " : " ") + $"«{firstMachine}».";
        objective.Text = Side == null
            ? $"Красные захватывают рощу за {hold} с подряд. Синие выигрывают, если к концу {minutes} мин захват не завершён."
            : Side == opening.EndWhen
                ? $"{capture} Удерживайте позицию {hold} с подряд без защитников."
                : $"Не дайте машинам захвата удержать круг {hold} с подряд. Если за {minutes} мин захват не завершится, вы победите.";
        explanation.Text = Side == null
            ? "Вы видите обе стороны. Выберите участника, чтобы изучить его решения и доступные ему сведения."
            : "В подготовке отмечены машины захвата и обороны. Выберите маршрут разведчика, чтобы его доклады помогли вести отряд.";
        launch.Text = "    " + (Side == null ? "Подготовить наблюдение" : $"Подготовить бой за {TeamPresentation.Genitive(Side)}");
        Explain("");
    }

    public void Present(AtlasReturn? session, string mapCaption, string detail)
    {
        bool open = session != null;
        // Keep Tab order left to right when the file moves into the middle.
        if (open != (sessionReturn != null))
            MoveChild(second.Button, file.Button.GetIndex());
        sessionReturn = session;
        map.Text = mapCaption;
        first.Button.Name = open ? nameof(AtlasPage.Session) : "Entry0";
        first.Button.TooltipText = detail;
        Paint(first.Button, open ? AtlasAction.Selected : AtlasAction.Link);
        if (session != null)
            first.Set(session.Caption, detail, threeLines: true);
        else
            second.Set("Собрать свой бой", "Выберите карту, технику и роли участников.");
        (open ? second : first).Set("Другие типы боя", "Захват, выживание, флаг или оборона на истощение.");
        second.Button.Position = new(open ? 770 : 396, 620);
        file.Button.Position = new(open ? 396 : 770, 620);
        Explain("");
    }

    public void ShowSave(string? missingSave, string? detail)
    {
        var resume = file.Button;
        resume.Disabled = missingSave != null;
        resume.FocusMode = resume.Disabled ? FocusModeEnum.None : FocusModeEnum.All;
        file.Title.AddThemeColorOverride("font_color", resume.Disabled ? Muted : Ink);
        string mark = detail == null ? "Файл найден · F9\nОтметка неизвестна" : $"F9 · при последней проверке\n{detail}";
        file.Set("Загрузить из файла", missingSave ?? mark, threeLines: detail != null);
        string hint = detail == null ? file.Detail.Text : $"Последняя подтверждённая отметка · F9\n{detail}\nФайл мог измениться.";
        resume.AccessibilityDescription = hint;
        resume.TooltipText = missingSave != null && file.Detail.GetLineCount() <= file.Detail.GetVisibleLineCount()
            ? "" : hint;
    }

    public void Explain(string message)
    {
        note.Text = message.Length > 0 ? message : "Сначала подготовка. Бой откроется на паузе.";
        note.TooltipText = message.Length > 0 ? message : "В подготовке можно изменить технику и указания. Текущий бой сохранится до подтверждения запуска нового.";
        note.AddThemeColorOverride("font_color", message.Length > 0 ? Rust : Muted);
    }
}
