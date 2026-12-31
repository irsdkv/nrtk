using Godot;

namespace Nrtk;

public partial class Battle
{
    private Action? cancelCommunicationVoice;

    private void AttachBattleInputVoice(TextEdit field, Func<bool> current, Func<string> target,
        Func<string, string?> suggest, Action reveal, Action<bool> reviewActive, Func<bool> canPrepare)
    {
        cancelCommunicationVoice?.Invoke();
        foreach (var child in battleVoiceMicHost.GetChildren())
        {
            battleVoiceMicHost.RemoveChild(child);
            child.QueueFree();
        }
        cancelCommunicationVoice = VoiceInput.Attach(battleVoiceMicHost, battleVoiceReviewHost,
            field, current, target, suggest, reveal, reviewActive, canPrepare);
        foreach (var status in battleVoiceReviewHost.GetChildren().OfType<Control>())
            status.VisibilityChanged += () => battleCommunication?.Layout();
    }

    private void CancelCommunicationVoice() => cancelCommunicationVoice?.Invoke();
}
