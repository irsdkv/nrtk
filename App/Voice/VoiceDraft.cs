namespace Nrtk;

internal enum VoiceDraftState { Ready, Starting, Recording, Recognizing, Review, Cancelled }

// A transcript belongs to one unchanged field and audience, never to the next editor.
internal sealed class VoiceDraft(VoiceSession session, string target, string originalText) : IDisposable
{
    public string Target { get; } = target;
    public string OriginalText { get; } = originalText;
    public VoiceDraftState State { get; private set; }
    public string Transcript { get; private set; } = "";
    public string Message { get; private set; } = "Микрофон выключен. Начните запись или введите текст ниже.";
    public bool Busy => State is VoiceDraftState.Starting or VoiceDraftState.Recording or VoiceDraftState.Recognizing;
    public TimeSpan Elapsed => session.Elapsed;
    public bool LimitReached => session.LimitReached;
    private int revision;

    public bool Validate(bool current, string target, string text)
    {
        if (State != VoiceDraftState.Cancelled && current && target == Target && text == OriginalText) return true;
        Dispose();
        return false;
    }

    public async Task StartAsync()
    {
        if (Busy || State == VoiceDraftState.Cancelled) return;
        int turn = ++revision;
        State = VoiceDraftState.Starting;
        Message = "Подготовка микрофона… Можно отменить ввод.";
        try
        {
            await session.StartAsync();
            if (turn != revision) return;
            State = VoiceDraftState.Recording;
            Message = "Идёт запись. Нажмите «Остановить»; предел — 02:00.";
        }
        catch (Exception error) { Failed(turn, error); }
    }

    public async Task FinishAsync()
    {
        if (State != VoiceDraftState.Recording) return;
        int turn = revision;
        bool limited = LimitReached;
        State = VoiceDraftState.Recognizing;
        Message = limited ? "Достигнут предел 02:00. Микрофон выключен; распознаём запись…"
            : "Микрофон выключен; распознаём запись…";
        try
        {
            string text = await session.FinishAsync();
            if (turn != revision) return;
            Transcript = text;
            State = VoiceDraftState.Review;
            Message = string.IsNullOrWhiteSpace(text) ? "Речь не распознана. Повторите запись или введите текст ниже."
                : limited ? "Запись остановлена на 02:00. Проверьте и исправьте текст."
                : "Микрофон выключен. Проверьте и исправьте текст.";
        }
        catch (Exception error) { Failed(turn, error); }
    }

    private void Failed(int turn, Exception error)
    {
        if (turn != revision) return;
        session.Cancel();
        State = VoiceDraftState.Ready;
        Message = error is VoiceException ? error.Message
            : "Не удалось выполнить голосовой ввод. Повторите запись или введите текст вручную.";
    }

    public bool TryInsert(string preview, bool replace, bool current, string target, string text, out string result,
        bool singleLine = false)
    {
        result = text;
        if (!Validate(current, target, text) || Busy || string.IsNullOrWhiteSpace(preview)) return false;
        if (singleLine && preview.IndexOfAny(['\r', '\n']) >= 0) return false;
        result = singleLine || replace || OriginalText.Length == 0 ? preview
            : OriginalText + (OriginalText.EndsWith('\n') ? "" : "\n") + preview;
        Dispose();
        return true;
    }

    public void Dispose()
    {
        if (State == VoiceDraftState.Cancelled) return;
        ++revision;
        State = VoiceDraftState.Cancelled;
        session.Dispose();
    }
}
