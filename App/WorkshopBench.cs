using Godot;

namespace Nrtk;

public partial class Workshop
{
    private Label composition = null!, capacity = null!, total = null!, load = null!, subtitle = null!;
    private readonly ColorRect editor = new() { Color = AtlasUi.Paper, Visible = false };
    private readonly VBoxContainer overview = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly ScrollContainer card = new() { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
    private readonly VBoxContainer actions = new() { Alignment = BoxContainer.AlignmentMode.End };
    private Button undoBuild = null!, publish = null!;
    private Label address = null!, price = null!;

    private static string Amount(double value) => value.ToString(value is > 0 and < .01 or >= 10000 ? "g3" : "0.##");
    private static string Kg(double value) => $"{Amount(value)} кг";

    private Button BenchButton(string label, Action pressed, bool primary = false)
    {
        var button = Button(label, pressed);
        AtlasUi.Paint(button, primary ? AtlasUi.Teal : AtlasUi.Pale, primary ? AtlasUi.White : AtlasUi.Ink);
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
        title = Place(Field(""), 16, 74, 411, 47);
        title.AddThemeFontOverride("font", AtlasUi.Display);
        title.AddThemeFontSizeOverride("font_size", 30);
        title.AddThemeColorOverride("font_uneditable_color", Ink);
        title.AddThemeStyleboxOverride("normal", Box(AtlasUi.Paper));
        title.AddThemeStyleboxOverride("read_only", Box(AtlasUi.Paper));
        title.TextChanged += _ => CopyEdited();
        Place(BenchButton("Каталог техники", () => Go(AtlasPage.Catalog)), 437, 84, 145, 41);
        Place(BenchButton("Проверить", Check), 590, 84, 98, 41);
        Place(BenchButton("В черновики", () => Save(false)), 696, 84, 115, 41).TooltipText =
            "Сохранить работу, чтобы продолжить позже.\nОткройте «Каталог» → «Черновики». Для боя нужна версия.";
        publish = Place(BenchButton("", () => Save(true), true), 819, 84, 214, 41);
        Place(BenchButton("←  Назад", Back), 1041, 84, 99, 41).TooltipText = "Вернуться на предыдущий экран";

        var summary = Place(new HBoxContainer(), 24, 129, 749, 22);
        summary.AddThemeConstantOverride("separation", 10);
        subtitle = AtlasUi.Text("", 14, AtlasUi.Muted);
        subtitle.MouseFilter = MouseFilterEnum.Pass;
        subtitle.CustomMinimumSize = new(270, 22);
        summary.AddChild(subtitle);
        price = AtlasUi.Text("", 14, AtlasUi.Teal, true);
        price.HorizontalAlignment = HorizontalAlignment.Center;
        price.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        summary.AddChild(price);
        address = Place(AtlasUi.Text("", 14, AtlasUi.Deep, true), 782, 129, 358, 22);
        address.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var line in new[] { price, address })
        {
            line.ClipText = true;
            line.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            line.MouseFilter = MouseFilterEnum.Pass;
        }

        Place(new ColorRect { Color = AtlasUi.Rule }, 239, 156, 1, 584);
        composition = Place(AtlasUi.Text("", 13, AtlasUi.Muted, true), 20, 156, 209, 27);
        tree.Columns = 2;
        tree.SelectMode = Tree.SelectModeEnum.Row;
        tree.SetColumnExpand(1, false);
        tree.SetColumnCustomMinimumWidth(1, 64);
        tree.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        StylePartRows(tree, Box(AtlasUi.Deep));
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
        tree.AddThemeConstantOverride("v_separation", 11);
        tree.AddThemeConstantOverride("item_margin", 11);
        Place(tree, 18, 188, 210, 342);
        tree.ItemSelected += () =>
        {
            if (tree.GetSelected() is { } row) Select(row.GetMetadata(0).AsString());
        };
        capacity = Place(AtlasUi.Text("", 13, AtlasUi.Muted, true), 20, 533, 210, 27);
        Label Metric(string label, int y)
        {
            Place(new ColorRect { Color = AtlasUi.Rule }, 20, y, 204, 1);
            Place(AtlasUi.Text(label, 14, AtlasUi.Ink), 20, y + 1, 72, 34);
            var value = Place(AtlasUi.Text("", 14, AtlasUi.Ink, true), 95, y + 1, 129, 34);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            return value;
        }
        total = Metric("Масса", 564);
        load = Metric("Загрузка", 600);
        Place(BenchButton("+ Модуль", PartsMenu), 20, 650, 90, 39);
        Place(BenchButton("+ Платформа", NewPlatform), 115, 650, 113, 39)
            .TooltipText = "Создать новую сборку вместо текущей";
        undoBuild = Place(BenchButton("Отменить правку", UndoBuild), 20, 696, 208, 44);
        undoBuild.ClipText = true;
        undoBuild.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;

        Place(view, 256, 156, 532, 500);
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
        Place(new ColorRect { Color = new("e0e7d8") }, 256, 663, 532, 77);
        Place(new ColorRect { Color = AtlasUi.Teal }, 256, 663, 3, 77);
        message = Place(AtlasUi.Text("", 15, AtlasUi.Deep, true), 273, 664, 499, 75);
        message.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        message.ClipText = true;
        message.MouseFilter = MouseFilterEnum.Pass;

        Place(new ColorRect { Color = new("ebe7d8") }, 804, 156, 336, 584);
        Place(card, 822, 172, 304, 426);
        card.AddChild(overview);
        overview.AddThemeConstantOverride("separation", 10);
        actions.AddThemeConstantOverride("separation", 8);
        Place(actions, 822, 607, 300, 116);
        LayoutEditor();
    }

    private void LayoutEditor()
    {
        Place(editor, 804, 156, 336, 584);
        heading = AtlasUi.Place(editor, AtlasUi.Text("", 18, Ink, true), 0, 0, 226, 35);
        heading.ClipText = true;
        AtlasUi.Place(editor, BenchButton("К обзору", CloseDetails), 234, 0, 102, 35);
        section = AtlasUi.Place(editor, Choice([]), 0, 46, 336, 36);
        section.ItemSelected += i =>
        {
            if (!Clean()) { section.Select(page); return; }
            ShowPage((int)i);
            SettingsGuide();
        };
        AtlasUi.Place(editor, scroll, 0, 93, 336, 440);
        scroll.AddChild(fields);
        apply = AtlasUi.Place(editor, BenchButton("Применить", Apply, true), 0, 544, 170, 39);
        AtlasUi.Place(editor, BenchButton("Сбросить поля", () =>
        {
            ShowPage(page, item);
            Say("Поля восстановлены из рабочей копии.");
        }), 178, 544, 158, 39);
    }

    private void Details(int index = 0)
    {
        if (!Clean()) return;
        Properties(index);
        editor.Show();
        card.Hide();
        actions.Hide();
        SettingsGuide();
    }

    private void SettingsGuide()
    {
        Say(page == 0
            ? "Вы задаёте игровые свойства этого узла в рабочей копии. Чтобы добавить другой узел из каталога, выберите «+ Модуль»."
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
