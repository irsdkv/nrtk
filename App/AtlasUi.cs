using Godot;

namespace Nrtk;

internal enum AtlasPage { Home, Setup, Catalog, Constructor, Session, Modes }

internal static class AtlasUi
{
    public static readonly Color Ink = new("122f2c"), Deep = new("1b443e"), Teal = new("006b61"),
        Paper = new("f5f1e5"), Pale = new("e8e2cf"), Gold = new("eab651"), Rust = new("a6402b"),
        Rule = new("bec5b3"), Muted = new("50655b"), White = new("fffdf4");

    public static Font Body { get; } = new SystemFont { FontNames = ["Helvetica Neue", "Arial", "DejaVu Sans"] };
    public static Font Bold { get; } = new SystemFont { FontNames = ["Helvetica Neue", "Arial", "DejaVu Sans"], FontWeight = 700 };
    public static Font Display { get; } = new SystemFont { FontNames = ["Georgia", "Times New Roman", "DejaVu Serif"] };

    public static string ElapsedClock(long us) =>
        $"{us / 3_600_000_000:00}:{us / 60_000_000 % 60:00}:{us % 60_000_000 / 1_000_000m:00.######}";

    public static T Place<T>(Control parent, T child, int x, int y, int width, int height) where T : Control
    {
        parent.AddChild(child);
        child.Position = new(x, y);
        child.Size = new(width, height);
        return child;
    }

    // Keep the first screen available after a plain dotnet build, before any editor import.
    public static TextureRect Art(string name)
    {
        using var stream = typeof(AtlasUi).Assembly.GetManifestResourceStream($"Atlas/{name}.png")
            ?? throw new InvalidDataException($"Нет иллюстрации «{name}».");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        using var image = new Image();
        if (image.LoadPngFromBuffer(bytes) != Error.Ok)
            throw new InvalidDataException($"Не удалось прочитать иллюстрацию «{name}».");
        return new TextureRect
        {
            Texture = ImageTexture.CreateFromImage(image), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
    }

    public static Label Text(string text, int size, Color color, bool bold = false)
    {
        var label = new Label
        {
            Text = text, VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        label.AddThemeFontOverride("font", bold ? Bold : Body);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    public static void Paint(Button button, Color fill, Color ink, int radius = 5)
    {
        StyleBoxFlat Box(Color color)
        {
            var box = new StyleBoxFlat { BgColor = color };
            box.SetCornerRadiusAll(radius);
            return box;
        }

        button.AddThemeStyleboxOverride("normal", Box(fill));
        button.AddThemeStyleboxOverride("hover", Box(fill.Lerp(ink, .10f)));
        var pressed = Box(fill.Lerp(ink, .17f));
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeStyleboxOverride("disabled", Box(Pale));
        var focus = Box(Colors.Transparent);
        focus.BorderColor = new("d58928");
        focus.SetBorderWidthAll(3);
        button.AddThemeStyleboxOverride("focus", focus);
        foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
            button.AddThemeColorOverride(state, ink);
        button.AddThemeColorOverride("font_disabled_color", Muted);
    }

    public static Button ActionButton(string text, Action action, Color? fill = null, Color? ink = null)
    {
        var button = new Button { Text = text };
        button.AddThemeFontOverride("font", Bold);
        button.AddThemeFontSizeOverride("font_size", 15);
        Paint(button, fill ?? Teal, ink ?? White);
        button.Pressed += action;
        return button;
    }

    public static Button Brand(Action home)
    {
        var button = ActionButton("", home, Ink, White);
        button.Name = "AtlasBrand";
        button.TooltipText = "На главную · Первый бой";
        Place(button, Art("logo"), 4, 10, 40, 35);
        Place(button, Text("НРТК", 22, White, true), 55, 0, 68, 54);
        return button;
    }

    public static Control Header(AtlasPage current, Action<AtlasPage> go, bool hasSession, Label? caption = null)
    {
        var header = new ColorRect { Color = Ink, Size = new(1160, 64), Name = "AtlasHeader" };
        Place(header, Brand(() => go(AtlasPage.Home)), 20, 5, 128, 54);
        Place(header, new ColorRect { Color = new("59706a") }, 168, 20, 1, 24);
        int left = 183;
        void Tab(AtlasPage page, string caption)
        {
            bool active = page == current;
            var text = active ? new Color("ffeabe") : new Color("d5e3da");
            var button = ActionButton(caption, () => go(page), Ink, text);
            button.Name = page.ToString();
            var font = active ? Bold : Body;
            button.AddThemeFontOverride("font", font);
            int width = 20 + (int)Math.Ceiling(font.GetStringSize(caption, fontSize: 15).X);
            Place(header, button, left, 0, width, 64);
            if (active)
                Place(button, new ColorRect { Color = Gold, MouseFilter = Control.MouseFilterEnum.Ignore }, 10, 61, width - 20, 3);
            left += width + 4;
        }
        Tab(AtlasPage.Home, "Первый бой");
        if (current != AtlasPage.Session) Tab(AtlasPage.Modes, "Типы боя");
        Tab(AtlasPage.Setup, "Подготовка");
        Tab(AtlasPage.Catalog, "Каталог");
        Tab(AtlasPage.Constructor, "Конструктор");
        if (hasSession)
            Place(header, ActionButton("К текущему бою  ›", () => go(AtlasPage.Session), Deep, White), 942, 12, 194, 40)
                .Name = nameof(AtlasPage.Session);
        else
            Place(header, caption ?? Text("ДОЛИНА    /    СИМУЛЯТОР", 13, new("d0ded2"), true), 886, 0, 250, 64)
                .HorizontalAlignment = HorizontalAlignment.Right;
        return header;
    }
}
