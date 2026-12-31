using Godot;

namespace Nrtk;

public partial class Battle
{
    private static void BindTextSubmit(TextEdit field, Button primary, Func<bool> current)
    {
        field.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true } key || key.Keycode is not (Key.Enter or Key.KpEnter) ||
                key.ShiftPressed || key.CtrlPressed || key.AltPressed || key.MetaPressed ||
                !field.Editable || !field.IsVisibleInTree() || !field.HasFocus() || field.HasImeText()) return;
            field.AcceptEvent();
            if (key.Echo || !current() || primary.Disabled || !primary.IsVisibleInTree()) return;
            primary.EmitSignal(BaseButton.SignalName.Pressed);
        };
    }
}
