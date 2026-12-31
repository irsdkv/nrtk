using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private Label composition = null!, sourceVersion = null!, subtitle = null!, address = null!;
    private Label total = null!, free = null!, load = null!, price = null!, comparison = null!;
    private readonly ColorRect editor = new() { Color = A.Paper, Visible = false };
    private readonly VBoxContainer overview = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkBegin };
    private readonly ScrollContainer card = new() { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
    private readonly VBoxContainer actions = new() { Alignment = BoxContainer.AlignmentMode.End };
    private Button undoBuild = null!, publish = null!;
    private Button returnButton = null!, checkCopy = null!;

    private static string Amount(double value) => value.ToString(value is > 0 and < .01 or >= 10000 ? "g3" : "0.##");
    private static string Kg(double value) => $"{Amount(value)} кг";

    private Button BenchButton(string label, Action pressed, bool primary = false)
    {
        var button = Button(label, pressed);
        A.Paint(button, primary ? AtlasAction.Primary : AtlasAction.Secondary);
        button.AddThemeFontOverride("font", AtlasUi.Bold);
        return button;
    }

    private void ShowUndo()
    {
        undoBuild.Disabled = history.Count == 0 || trial != null;
        if (!history.TryPeek(out var last))
        {
            undoBuild.Text = "Отменить правку";
            undoBuild.TooltipText = "";
            return;
        }
        var hint = last.Hint;
        string title = $"Отменить · {hint.Action}";
        string full = hint.Change == null ? title : $"{title} {hint.Change}";
        var font = undoBuild.GetThemeFont("font");
        if (font.GetStringSize(full, fontSize: undoBuild.GetThemeFontSize("font_size")).X <= undoBuild.Size.X - 12)
            title = full;
        undoBuild.Text = $"{title}\n{hint.Subject.ReplaceLineEndings(" ")}";
        undoBuild.TooltipText = $"{full}\n{hint.Subject}\nВернётся состояние рабочей копии до этой правки.";
    }

    private void Layout()
    {
        Place(new ColorRect { Color = AtlasUi.Paper }, 0, 64, 1160, 696);
        title = Place(Field(""), 24, 74, 354, 44);
        title.PlaceholderText = title.AccessibilityName = "Имя сборки";
        title.AddThemeFontOverride("font", A.Display);
        title.AddThemeFontSizeOverride("font_size", 28);
        title.AddThemeColorOverride("font_uneditable_color", Ink);
        title.AddThemeColorOverride("font_placeholder_color", A.Rust);
        title.TextChanged += _ => CopyEdited();

        Label Line(Label label, int x, int y, int w, int h)
        {
            label.ClipText = true;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.MouseFilter = MouseFilterEnum.Pass;
            return Place(label, x, y, w, h);
        }

        sourceVersion = Line(A.Heading("", 24), 474, 75, 252, 43);
        subtitle = Line(A.Text("", 15, A.Muted), 24, 119, 719, 25);
        var titleVoiceStatus = Place(new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }, 24, 119, 719, 28);
        buildNameVoice = Place(new FieldVoiceRow(titleVoiceStatus)
        {
            StatusVisible = visible => { if (GodotObject.IsInstanceValid(subtitle)) subtitle.Visible = !visible; }
        }, 386, 78, 72, 36);
        buildNameVoice.Register(title, "Имя сборки", () =>
        {
            var captured = draft;
            return (() => trial == null && ReferenceEquals(captured, draft), $"Имя сборки · «{draft.Id}»");
        });

        address = Line(A.Text("", 15, A.Deep, true), 755, 119, 381, 25);
        address.HorizontalAlignment = HorizontalAlignment.Right;
        checkCopy = Place(BenchButton("Проверить", Check), 736, 78, 104, 40);
        var saveDraft = Place(BenchButton("В черновики", () => Save(false)), 849, 78, 120, 40);
        saveDraft.TooltipText =
            "Сохранить работу, чтобы продолжить позже.\nОткройте «Каталог» → «Черновики». Для боя нужна версия.";
        returnButton = Place(BenchButton("", Back), 980, 78, 156, 40);

        Place(new ColorRect { Color = A.Rule }, 239, 152, 1, 516);
        composition = Place(A.Text("", 14, A.Muted, true), 24, 148, 208, 27);
        tree.AutoTooltip = false;
        tree.Columns = 2;
        tree.SelectMode = Tree.SelectModeEnum.Row;
        tree.SetColumnExpand(1, false);
        tree.SetColumnCustomMinimumWidth(1, 70);
        tree.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        var selectedRow = Box(A.Sage);
        selectedRow.BorderWidthLeft = 4;
        selectedRow.BorderColor = A.Teal;
        StylePartRows(tree, selectedRow);
        tree.AddThemeStyleboxOverride("hovered", Box(A.White));
        tree.AddThemeColorOverride("font_selected_color", A.Deep);
        tree.AddThemeColorOverride("font_hovered_selected_color", A.Deep);
        foreach (var name in new[] { "arrow", "arrow_collapsed", "arrow_collapsed_mirrored" })
        {
            using var icon = tree.GetThemeIcon(name).GetImage();
            for (int y = 0; y < icon.GetHeight(); y++)
                for (int x = 0; x < icon.GetWidth(); x++)
                    icon.SetPixel(x, y, new Color(Ink, Math.Min(1, 2 * icon.GetPixel(x, y).A)));
            tree.AddThemeIconOverride(name, ImageTexture.CreateFromImage(icon));
        }
        tree.AddThemeFontOverride("font", AtlasUi.Body);
        tree.AddThemeFontSizeOverride("font_size", 14);
        tree.AddThemeConstantOverride("v_separation", 9);
        tree.AddThemeConstantOverride("item_margin", 11);
        Place(tree, 20, 178, 210, 309);
        tree.ItemSelected += () =>
        {
            if (tree.GetSelected() is { } row) Select(row.GetMetadata(0).AsString());
        };
        Place(new ColorRect { Color = A.Rule }, 24, 489, 202, 1);
        Place(BenchButton("+ Модуль", PartsMenu), 24, 502, 202, 40);
        Place(BenchButton("Новая сборка", NewPlatform), 24, 551, 202, 40)
            .TooltipText = "Создать сборку на новой платформе вместо текущей";
        undoBuild = Place(BenchButton("Отменить правку", UndoBuild), 20, 600, 210, 55);
        A.Paint(undoBuild, AtlasAction.Link);
        undoBuild.ClipText = true;
        undoBuild.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;

        Place(view, 256, 152, 532, 431);
        view.Selected += Select;
        view.Moved += (value, id) =>
        {
            if (id == selected && Clean()) Preview(value);
            else view.Present(draft, selected);
        };
        view.LayerChanged += _ =>
        {
            Overview();
            if (!dirty) Guide();
        };
        Place(new ColorRect { Color = A.Sage }, 256, 588, 532, 80);
        Label Metric(string name, int x, int width)
        {
            Place(A.Text(name, 14, A.Muted, true), x, 592, width, 22);
            return Line(A.Text("", 16, A.Deep, true), x, 614, width, 26);
        }
        total = Metric("Масса машины", 269, 172);
        free = Metric("Свободно на борту", 446, 164);
        price = Metric("Штатная цена", 618, 162);
        load = Line(A.Text("", 13, A.Muted), 269, 641, 249, 22);
        comparison = Line(A.Text("", 13, A.Muted), 522, 641, 252, 22);
        comparison.HorizontalAlignment = HorizontalAlignment.Right;

        Place(new ColorRect { Color = new("ebe7d8") }, 804, 152, 332, 516);
        Place(card, 820, 166, 304, 350);
        var bar = card.GetVScrollBar();
        bar.FocusMode = FocusModeEnum.All;
        bar.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true } key) return;
            double step = key.Keycode switch
            {
                Key.Up => -32, Key.Down => 32, Key.Pageup => -bar.Page, Key.Pagedown => bar.Page, _ => 0
            };
            if (step == 0) return;
            bar.Value += step;
            bar.AcceptEvent();
        };
        var inset = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        inset.AddThemeConstantOverride("margin_right", 8);
        card.AddChild(inset);
        inset.AddChild(overview);
        overview.AddThemeConstantOverride("separation", 8);
        actions.AddThemeConstantOverride("separation", 6);
        Place(actions, 820, 528, 300, 127);
        LayoutEditor();

        Place(new ColorRect { Color = A.Rule }, 24, 685, 1112, 1);
        message = Place(A.Text("", 15, A.Ink), 24, 686, 815, 74);
        message.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        message.ClipText = true;
        message.MouseFilter = MouseFilterEnum.Pass;
        publish = Place(BenchButton("", () => Save(true), true), 855, 700, 281, 46);
        publish.AddThemeFontSizeOverride("font_size", 16);
        void Admission() => saveDraft.Disabled = publish.Disabled = buildNameVoice.Busy || propertyNumberVoice.Busy;
        buildNameVoice.ActivityChanged += Admission;
        propertyNumberVoice.ActivityChanged += Admission;
        saveDraft.TreeExiting += () =>
        {
            buildNameVoice.ActivityChanged -= Admission;
            propertyNumberVoice.ActivityChanged -= Admission;
        };
    }

    private void LayoutEditor()
    {
        Place(editor, 804, 152, 336, 516);
        heading = AtlasUi.Place(editor, A.Heading("", 23), 0, 0, 226, 35);
        heading.ClipText = true;
        heading.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        heading.MouseFilter = MouseFilterEnum.Pass;
        AtlasUi.Place(editor, BenchButton("К обзору", CloseDetails), 234, 0, 102, 35);
        section = AtlasUi.Place(editor, Choice([]), 0, 46, 336, 36);
        section.ItemSelected += i =>
        {
            if (!Clean()) { section.Select(page); return; }
            ShowPage((int)i);
            SettingsGuide();
        };
        AtlasUi.Place(editor, scroll, 0, 93, 336, 374);
        propertyNumberVoice = AtlasUi.Place(editor, new FieldVoiceRow { Name = "PropertyNumericVoice", ReviewActive = active => apply.Disabled = active, RevealField = field => scroll.EnsureControlVisible(field) }, 0, 93, 336, 56);
        void LayoutNumericVoice()
        {
            float height = propertyNumberVoice.Visible ? Math.Max(56, propertyNumberVoice.GetCombinedMinimumSize().Y) : 0;
            propertyNumberVoice.Size = new(336, height);
            float inset = height > 0 ? height + 4 : 0;
            scroll.Position = new(0, 93 + inset);
            scroll.Size = new(336, 374 - inset);
        }
        propertyNumberVoice.VisibilityChanged += LayoutNumericVoice;
        propertyNumberVoice.MinimumSizeChanged += LayoutNumericVoice;
        scroll.AddChild(fieldInset);
        fieldInset.AddChild(fields);
        apply = AtlasUi.Place(editor, BenchButton("Применить", Apply, true), 0, 477, 170, 39);
        AtlasUi.Place(editor, BenchButton("Сбросить поля", () =>
        {
            ShowPage(page, item);
            Say("Поля восстановлены из рабочей копии.");
        }), 178, 477, 158, 39);
    }

    private void Details(int index = 0, int? channel = null)
    {
        if (!Clean()) return;
        editor.Show();
        Properties(index, channel);
        card.Hide();
        actions.Hide();
        SettingsGuide();
    }

    private void SettingsGuide()
    {
        Say(page == 0
            ? "Здесь вы задаёте свойства узла в рабочей копии. Для выбора другого узла откройте «+ Модуль».\nВ полях — точные значения. В сводке под моделью числа округлены."
            : "Выберите раздел настройки. Правки относятся только к рабочей копии.");
    }

    private void CloseDetails()
    {
        if (!Clean()) return;
        editor.Hide();
        Overview();
        Guide();
    }

    private void PartsMenu()
    {
        if (Clean()) BrowseParts(null);
    }
}
