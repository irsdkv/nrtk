using Godot;
using static Nrtk.AtlasUi;

namespace Nrtk;

internal partial class FirstBattle : Control
{
    private readonly Button[] roles = new Button[3];
    private Button launch = null!, resume = null!;
    private Label objective = null!, explanation = null!, saved = null!, note = null!;
    private Control header = null!;
    private AtlasReturn? sessionReturn;
    public string? Side { get; private set; }

    public void Build(Action<AtlasPage> go, Action start, Action load)
    {
        Name = "FirstBattle";
        Size = new(1160, 760);
        Place(this, new ColorRect { Color = Paper }, 0, 0, 1160, 760);
        header = Place(this, Header(AtlasPage.Home, go, null), 0, 0, 1160, 64);
        Place(this, Art("hero"), 0, 64, 1160, 534);
        Place(this, Text("△", 20, Deep), 43, 94, 25, 34);
        Place(this, Text("ЛЕСОСТЕПЬ  ·  НАЗЕМНЫЙ БОЙ  ·  60 С", 14, Deep, true), 74, 96, 410, 32);
        Place(this, Text("Первый бой", 54, Ink), 42, 124, 480, 75).AddThemeFontOverride("font", Display);
        objective = Paragraph(this, 42, 209, 430, 87, 18, Ink);
        Place(this, new ColorRect { Color = Rule }, 42, 315, 435, 1);
        Place(this, Text("За кого вы играете?", 18, Ink, true), 42, 327, 435, 35);
        Place(this, new ColorRect { Color = new("98ab9b") }, 42, 364, 435, 40);
        string[] names = ["Север", "Юг", "Исследователь"];
        var group = new ButtonGroup();
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            var role = ActionButton(names[i], () => Choose(index));
            role.Name = $"Role{index}";
            role.ToggleMode = true;
            role.ButtonGroup = group;
            role.ButtonPressed = i == 0;
            roles[i] = Place(this, role, 43 + i * 145, 365, 144, 38);
        }

        explanation = Paragraph(this, 42, 409, 435, 62, 16, Deep);
        explanation.AddThemeConstantOverride("line_spacing", 1);
        launch = Place(this, ActionButton("", start), 42, 476, 435, 51);
        launch.Name = "LaunchFirst";
        launch.AddThemeFontSizeOverride("font_size", 17);
        launch.Alignment = HorizontalAlignment.Left;
        Place(launch, Text("→", 24, White), 394, 0, 32, 51);
        note = Paragraph(this, 42, 531, 475, 62, 15, Rust);
        note.ClipText = true;
        note.MouseFilter = MouseFilterEnum.Pass;
        Place(this, Text("01    /    06    ·    ДОЛИНА", 14, White, true), 900, 552, 235, 34)
            .HorizontalAlignment = HorizontalAlignment.Right;

        Place(this, new ColorRect { Color = Rule }, 0, 598, 1160, 1);
        for (int i = 0; i < 2; i++)
            Place(this, new ColorRect { Color = Rule }, 393 + i * 374, 625, 1, 110);
        Entry(0, "stamp-map", "Собрать свой бой", "Выберите сценарий, роль и технику сторон.",
            () => go(AtlasPage.Setup));
        Entry(1, "stamp-catalog", "Каталог техники", "Изучите образцы или создайте свою сборку.",
            () => go(AtlasPage.Catalog));
        (resume, saved) = Entry(2, "stamp-save", "Загрузить из файла", "", load);
        Choose(0);
    }

    private static Label Paragraph(Control parent, int x, int y, int w, int h, int size, Color color)
    {
        var text = Text("", size, color);
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.AddThemeConstantOverride("line_spacing", 3);
        return Place(parent, text, x, y, w, h);
    }

    private (Button, Label) Entry(int index, string art, string title, string detail, Action action)
    {
        var button = Place(this, ActionButton("", action, Paper, Ink), 24 + index * 374, 613, 363, 132);
        button.Name = $"Entry{index}";
        button.TooltipText = title;
        Place(button, Art(art), 8, 26, 80, 80);
        Place(button, Text(title + "  ›", 18, Ink, true), 98, 26, 262, 30);
        var caption = Paragraph(button, 98, 56, 245, 50, 15, Muted);
        caption.Text = detail;
        return (button, caption);
    }

    private void Choose(int index)
    {
        Side = index == 2 ? null : roles[index].Text;
        for (int i = 0; i < roles.Length; i++)
            Paint(roles[i], i == index ? Deep : Paper, i == index ? White : Ink, 0);
        objective.Text = Side == null
            ? "К концу боя каждой стороне нужна машина в зоне цели с исправным орудием (нагрузкой), питанием, управлением и хотя бы одним зарядом."
            : $"К концу боя {(index == 0 ? "«Атлас» должен" : "«Вега» должна")} быть в зоне цели. Нужны питание, управление, исправное орудие (нагрузка) и хотя бы один заряд.";
        explanation.Text = Side == null
            ? "Вы видите обе стороны и можете изучить, почему операторы приняли свои решения."
            : $"Оператор «{(index == 0 ? "Альфа" : "Бета")}» сам ведёт машину в зону и может потратить все 4 заряда. С указанием «Без воздействия» он едет по плану, но не стреляет.";
        launch.Text = "    " + (Side == null ? "Наблюдать за боем" : $"Играть за {Side}");
        Explain("");
    }

    public void Present(Action<AtlasPage> go, AtlasReturn? session)
    {
        if (sessionReturn != session)
        {
            sessionReturn = session;
            RemoveChild(header);
            header.QueueFree();
            header = Place(this, Header(AtlasPage.Home, go, sessionReturn), 0, 0, 1160, 64);
            MoveChild(header, 1);
        }
        Explain("");
    }

    public void ShowSave(string? missingSave, string? detail)
    {
        resume.Disabled = missingSave != null;
        resume.Modulate = resume.Disabled ? new Color(1, 1, 1, .72f) : Colors.White;
        saved.AutowrapMode = detail == null ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
        saved.ClipText = true;
        saved.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        saved.Text = missingSave ?? detail ?? "Файл найден · F9";
        resume.TooltipText = detail == null ? saved.Text : $"Последняя подтверждённая отметка · F9\n{detail}";
    }

    public void Explain(string message)
    {
        note.Text = message.Length > 0 ? message : "Снимок — данные о машине на момент замера.";
        note.TooltipText = message;
        note.AddThemeColorOverride("font_color", message.Length > 0 ? Rust : Deep);
    }
}
