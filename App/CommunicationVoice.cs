using Godot;

namespace Nrtk;

public partial class Battle
{
    private Action? cancelCommunicationVoice;

    partial void AttachCommunicationVoice(Control actions, TextEdit text, Func<bool> current, Func<string> target)
    {
        cancelCommunicationVoice?.Invoke();
        cancelCommunicationVoice = VoiceInput.Attach(actions, text, current, target);
    }

    partial void CancelCommunicationVoice() => cancelCommunicationVoice?.Invoke();
}
