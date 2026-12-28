using Godot;

namespace Nrtk;

internal enum AtlasPage { Home, Setup, Catalog, Constructor, Session, Modes, Results }

internal sealed record AtlasReturn(AtlasPage Destination, string Caption);

internal enum AtlasAction { Primary, Secondary, Link, Choice, Selected, Danger }

internal static partial class AtlasUi
{
    public static readonly Color Ink = new("122f2c"), Deep = new("1b443e"), Teal = new("006b61"),
        Paper = new("f5f1e5"), Pale = new("e8e2cf"), Gold = new("eab651"), Rust = new("a6402b"),
        Sage = new("dfece1"), Warm = new("f3e5c0"), Edge = new("6f8174"),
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

    public static Label Heading(string text, int size = 34)
    {
        var label = Text(text, size, Ink);
        label.AddThemeFontOverride("font", Display);
        return label;
    }

    private static StyleBoxFlat Frame(Color fill, int inset, Color? edge = null, int radius = 4)
    {
        var box = new StyleBoxFlat { BgColor = fill, ContentMarginLeft = inset, ContentMarginRight = inset };
        box.SetCornerRadiusAll(radius);
        if (edge is { } color)
        {
            box.BorderColor = color;
            box.SetBorderWidthAll(1);
            box.ContentMarginTop = box.ContentMarginBottom = 0;
        }
        return box;
    }

    private static StyleBoxFlat Focus(Color stroke, int radius = 4)
    {
        var focus = Frame(Colors.Transparent, 0, radius: radius);
        focus.BorderColor = stroke;
        focus.SetBorderWidthAll(3);
        return focus;
    }

    public static void StyleDetails(ScrollContainer scroll, string name)
    {
        scroll.DrawFocusBorder = true;
        scroll.ScrollHintMode = ScrollContainer.ScrollHintModeEnum.TopAndBottom;
        var ring = Focus(new("ad5200"));
        ring.SetContentMarginAll(5);
        scroll.AddThemeStyleboxOverride("focus", ring);
        var bar = scroll.GetVScrollBar();
        bar.AccessibilityName = name;
        bar.FocusMode = Control.FocusModeEnum.All;
        bar.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true } key) return;
            double step = key.Keycode switch
            {
                Key.Pagedown => bar.Page, Key.Pageup => -bar.Page,
                Key.Down => 24, Key.Up => -24, _ => 0
            };
            if (step == 0) return;
            bar.Value += step;
            bar.AcceptEvent();
        };
    }

    public static void Paint(Button button, Color fill, Color ink, int radius = 5, int inset = 0)
    {
        StyleBoxFlat Box(Color color) => Frame(color, inset, radius: radius);
        SetStates(button, Box(fill), Box(fill.Lerp(ink, .10f)), Box(fill.Lerp(ink, .17f)),
            Box(Pale), Focus(new("d58928"), radius), ink);
    }

    public static void Paint(Button button, AtlasAction role, int inset = 0)
    {
        var ink = role switch
        {
            AtlasAction.Primary => White,
            AtlasAction.Link => Teal,
            AtlasAction.Selected => Deep,
            AtlasAction.Danger => Rust,
            _ => Ink
        };
        StyleBoxFlat State(Color fill, Color? border)
        {
            var box = Frame(fill, inset, border);
            if (role == AtlasAction.Selected)
            {
                box.BorderColor = Teal;
                box.BorderWidthLeft = 4;
            }
            return box;
        }
        bool primary = role == AtlasAction.Primary;
        var normal = role switch
        {
            AtlasAction.Primary => Teal,
            AtlasAction.Selected => Sage,
            AtlasAction.Link => Colors.Transparent,
            _ => White
        };
        var hover = primary ? new Color("00544d") : role == AtlasAction.Danger ? Warm : new Color("d0e4d5");
        Color? outline = role is AtlasAction.Secondary or AtlasAction.Danger ? Edge : null;
        SetStates(button, State(normal, outline), State(hover, primary ? null : Teal),
            State(primary ? Deep : new Color("c9e4d3"), primary ? null : Teal),
            Frame(Pale, inset, Rule), Focus(primary ? new Color("ffdb7d") : new Color("ad5200")), ink);
    }

    private static void SetStates(Button button, StyleBoxFlat normal, StyleBoxFlat hover, StyleBoxFlat pressed,
        StyleBoxFlat disabled, StyleBoxFlat focus, Color ink)
    {
        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeStyleboxOverride("disabled", disabled);
        button.AddThemeStyleboxOverride("focus", focus);
        foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
            button.AddThemeColorOverride(state, ink);
        button.AddThemeColorOverride("font_disabled_color", Muted);
    }

    private static Button CreateButton(string text, Action action, int size)
    {
        var button = new Button { Text = text };
        button.AddThemeFontOverride("font", Bold);
        button.AddThemeFontSizeOverride("font_size", size);
        button.Pressed += action;
        return button;
    }

    public static Button ActionButton(string text, Action action, Color? fill = null, Color? ink = null)
    {
        var button = CreateButton(text, action, 15);
        Paint(button, fill ?? Teal, ink ?? White);
        return button;
    }

    public static Button ActionButton(string text, Action action, AtlasAction role)
    {
        var button = CreateButton(text, action, role == AtlasAction.Primary ? 16 : 15);
        Paint(button, role);
        return button;
    }

    public static void StyleField(LineEdit field, int size = 15, int left = 8)
    {
        var normal = Frame(White, 8, Edge);
        normal.ContentMarginLeft = left;
        field.AddThemeStyleboxOverride("normal", normal);
        field.AddThemeStyleboxOverride("focus", Focus(new("ad5200")));
        field.AddThemeStyleboxOverride("read_only", Frame(Pale, 8, Rule));
        field.AddThemeFontOverride("font", Body);
        field.AddThemeFontSizeOverride("font_size", size);
        field.AddThemeColorOverride("font_color", Ink);
        field.AddThemeColorOverride("font_uneditable_color", Muted);
        field.AddThemeColorOverride("font_placeholder_color", Muted);
        field.AddThemeColorOverride("caret_color", Teal);
        field.AddThemeColorOverride("selection_color", Teal);
        field.AddThemeColorOverride("font_selected_color", White);
        field.AddThemeColorOverride("clear_button_color", Muted);
        field.AddThemeColorOverride("clear_button_color_pressed", Teal);
    }

    private static readonly DpiTexture CheckedOption = DpiTexture.CreateFromString("""
        <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16">
          <circle cx="8" cy="8" r="7.5" fill="#006b61"/>
          <path d="M4 8l3 3 5-6" fill="none" stroke="#fffdf4" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>
        </svg>
        """);
    private static readonly DpiTexture UncheckedOption = DpiTexture.CreateFromString("""
        <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16">
          <circle cx="8" cy="8" r="6" fill="none" stroke="#50655b" stroke-width="2"/>
        </svg>
        """);

    public static void StyleChoice(OptionButton choice)
    {
        Paint(choice, AtlasAction.Secondary, 8);
        choice.AddThemeFontOverride("font", Body);
        choice.AddThemeFontSizeOverride("font_size", 15);
        choice.AddThemeConstantOverride("modulate_arrow", 1);
        var popup = choice.GetPopup();
        popup.AddThemeIconOverride("radio_checked", CheckedOption);
        popup.AddThemeIconOverride("radio_unchecked", UncheckedOption);
        popup.AddThemeStyleboxOverride("panel", Frame(White, 8, Edge));
        popup.AddThemeStyleboxOverride("hover", Frame(Sage, 8, Teal));
        popup.AddThemeColorOverride("font_color", Ink);
        popup.AddThemeColorOverride("font_hover_color", Ink);
        popup.AddThemeColorOverride("font_disabled_color", Muted);
        popup.AddThemeFontOverride("font", Body);
        popup.AddThemeFontSizeOverride("font_size", 15);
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

    public static Control Header(AtlasPage current, Action<AtlasPage> go, AtlasReturn? sessionReturn, Label? caption = null)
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
            button.AddThemeFontOverride("font", active ? Bold : Body);
            int width = 16 + (int)Math.Ceiling(Math.Max(Body.GetStringSize(caption, fontSize: 15).X,
                Bold.GetStringSize(caption, fontSize: 15).X));
            Place(header, button, left, 0, width, 64);
            if (active)
                Place(button, new ColorRect { Color = Gold, MouseFilter = Control.MouseFilterEnum.Ignore }, 10, 61, width - 20, 3);
            left += width + 4;
        }
        Tab(AtlasPage.Home, "Первый бой");
        Tab(AtlasPage.Modes, "Типы боя");
        Tab(AtlasPage.Setup, "Подготовка");
        Tab(AtlasPage.Catalog, "Каталог");
        Tab(AtlasPage.Constructor, "Конструктор");
        if (sessionReturn != null)
            Place(header, ActionButton(sessionReturn.Caption + "  ›", () => go(sessionReturn.Destination), Deep, White),
                942, 12, 194, 40)
                .Name = nameof(AtlasPage.Session);
        else if (caption != null)
            Place(header, caption, 916, 0, 220, 64).HorizontalAlignment = HorizontalAlignment.Right;
        return header;
    }
}
