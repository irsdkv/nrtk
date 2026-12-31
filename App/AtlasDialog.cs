using Godot;

namespace Nrtk;

internal static partial class AtlasUi
{
    public static RichTextLabel DialogText(int width, int height)
    {
        var text = new RichTextLabel { CustomMinimumSize = new(width, height), SelectionEnabled = true };
        text.AddThemeFontOverride("normal_font", Body);
        text.AddThemeFontSizeOverride("normal_font_size", 16);
        text.AddThemeColorOverride("default_color", Ink);
        return text;
    }

    public static void ShowError(Control owner, string title, string reason)
    {
        var body = DialogText(606, 150);
        body.Text = reason;
        ShowDialog(owner, new AcceptDialog { Title = title, OkButtonText = "Закрыть" }, body);
    }

    public static void ShowDialog(Control owner, AcceptDialog dialog, Control body, string? section = null,
        bool closeOnConfirm = true)
    {
        var shade = Place(owner, new ColorRect { Color = new("102b2acc") }, 0, 0, 1160, 760);
        dialog.Borderless = true;
        dialog.Transient = true;
        dialog.Exclusive = true;
        dialog.DialogHideOnOk = closeOnConfirm;
        shade.AddChild(dialog);
        var panel = Frame(Paper, 0);
        panel.SetContentMarginAll(28);
        dialog.AddThemeStyleboxOverride("panel", panel);
        dialog.AddThemeConstantOverride("buttons_min_width", 200);
        dialog.AddThemeConstantOverride("buttons_min_height", 44);
        var content = new VBoxContainer();
        content.AddThemeConstantOverride("separation", 14);
        dialog.AddChild(content);
        if (section != null) content.AddChild(Text(section, 14, Teal, true));
        content.AddChild(Heading(dialog.Title, 28));
        content.AddChild(body);

        void Style(Button button, AtlasAction role)
        {
            button.AddThemeFontOverride("font", Bold);
            button.AddThemeFontSizeOverride("font_size", 16);
            Paint(button, role, 12);
        }
        var focus = dialog.GetOkButton();
        Style(focus, AtlasAction.Primary);
        if (dialog is ConfirmationDialog confirmation)
        {
            focus = confirmation.GetCancelButton();
            Style(focus, AtlasAction.Secondary);
        }
        dialog.Canceled += shade.QueueFree;
        if (closeOnConfirm) dialog.Confirmed += shade.QueueFree;
        PopupDialog(owner, dialog, focus);
    }

    public static void PopupDialog(Control owner, Window dialog, Button focus)
    {
        dialog.PopupCentered();
        focus.GrabFocus();
        KeepDialogFocus(owner, dialog, focus);
    }

    public static void KeepDialogFocus(Control owner, Window dialog, Button fallback)
    {
        // Outside clicks can transfer keys to the root. Let child popups keep their focus.
        dialog.FocusExited += () => Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(dialog) || !dialog.IsInsideTree() || !dialog.Visible || !dialog.IsEmbedded() ||
                Window.GetFocusedWindow() != owner.GetWindow()) return;
            dialog.GrabFocus();
            fallback.GrabFocus();
        }).CallDeferred();
    }
}
