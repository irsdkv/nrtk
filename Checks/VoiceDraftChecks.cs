namespace Nrtk;

static class VoiceDraftChecks
{
    public static void Run() => RunAsync().GetAwaiter().GetResult();

    private static async Task RunAsync()
    {
        string audience = "Текст указания · выбрано 12: " + string.Join(", ", Enumerable.Range(1, 12).Select(i => $"«Участник {i}»"));
        var permission = Pending<bool>();
        var capture = new Capture { Start = permission.Task };
        int created = 0;
        using (var draft = new VoiceDraft(new VoiceSession(() => { created++; return capture; },
            (_, _) => Task.FromResult("Поздний текст")), audience, "Ручной черновик"))
        {
            Check.That(created == 0 && draft.Target == audience, "Opening a field is inert and pins all selected names");
            Task start = draft.StartAsync();
            await draft.StartAsync();
            Check.That(created == 1 && draft.State == VoiceDraftState.Starting, "Double start cannot create two captures");
            Check.That(!draft.Validate(true, audience + " и другой", "Ручной черновик"), "Audience change cancels pending permission");
            permission.SetResult(true);
            await start;
            Check.That(capture.Disposed && draft.State == VoiceDraftState.Cancelled && draft.Transcript == "",
                "Late start cannot revive an old target or overwrite a draft");
        }

        var words = Pending<string>();
        var delayed = new Capture();
        using (var draft = Create(delayed, (_, _) => words.Task))
        {
            await draft.StartAsync();
            Task finish = draft.FinishAsync();
            await draft.FinishAsync();
            Check.That(delayed.Finishes == 1, "Double stop cannot transcribe twice");
            Check.That(!draft.Validate(true, "Участник А", "Исправленный вручную текст"), "Manual edit invalidates the recorded baseline");
            words.SetResult("Не вставлять");
            await finish;
            Check.That(draft.State == VoiceDraftState.Cancelled && draft.Transcript == "" && delayed.Pcm.All(v => v == 0),
                "Late recognition after a field edit is discarded and audio cleared");
        }

        using (var draft = Create(new Capture(), (_, _) => Task.FromResult("Распознанный текст")))
        {
            await draft.StartAsync();
            await draft.FinishAsync();
            Check.That(draft.State == VoiceDraftState.Recognized && draft.Transcript == "Распознанный текст",
                "Finished recognition supplies one immutable result for the actual field");
            draft.Dispose();
            Check.That(!draft.Validate(true, "Участник А", "Старый текст"), "Consumed recognition cannot write again");
        }

        using (var draft = Create(new Capture(), (_, _) => Task.FromResult("")))
        {
            await draft.StartAsync();
            await draft.FinishAsync();
            Check.That(draft.Transcript.Length == 0 && draft.Message.Contains("не распознана"),
                "Empty speech supplies no replacement and has a Russian recovery message");
            Check.That(!draft.Validate(false, "Участник А", "Старый текст"), "Scene/role invalidation cancels the result");
        }

        Check.That(VoiceText.Separate(" новая фраза ", "Начало", "конец") == " новая фраза ",
            "Caret insertion separates new words from both unchanged surrounding words");
        Check.That(VoiceText.Separate("новая фраза.", "Начало ", ", конец") == "новая фраза.",
            "Existing whitespace and closing punctuation need no extra spaces");
        Check.That(VoiceText.Separate("текст", "«", "»") == "текст" &&
            VoiceText.Separate("слово", "строка\n", "\nконец") == "слово",
            "Quotes and line boundaries retain natural separation");
        Check.That(VoiceText.Before("А😀Б", 2) == "А😀" && VoiceText.After("А😀Б", 2) == "Б" &&
            VoiceText.Length("А😀Б") == 3, "Native Unicode column conversion preserves surrogate pairs");
        Check.That(VoiceText.SingleLine("один\r\nдва") == "один два", "Single-line dictation uses spaces for line boundaries");

        var limited = new Capture { LimitReached = true, Elapsed = TimeSpan.FromMinutes(2) };
        using (var draft = Create(limited, (_, _) => Task.FromResult("Фрагмент")))
        {
            await draft.StartAsync();
            Check.That(draft.Elapsed == TimeSpan.FromMinutes(2) && draft.LimitReached, "UI reads the real session cap and elapsed time");
            await draft.FinishAsync();
            Check.That(draft.Message.Contains("02:00") && draft.Transcript == "Фрагмент", "Cap reason remains visible with the bounded transcript");
        }

        var denied = new Capture { Start = Task.FromException(new VoiceException("Нет доступа к микрофону. Введите текст вручную.")) };
        using (var draft = Create(denied, (_, _) => Task.FromResult("")))
        {
            await draft.StartAsync();
            Check.That(!draft.Busy && draft.Message.Contains("вручную") && denied.Disposed, "Denied capture leaves manual recovery usable");

        }

        using (var draft = Create(new Capture(), (_, _) => throw new InvalidOperationException("internal details")))
        {
            await draft.StartAsync();
            await draft.FinishAsync();
            Check.That(!draft.Busy && draft.Message.Contains("вручную") && !draft.Message.Contains("internal details"),
                "Unexpected recognition error gives a useful Russian fallback");
        }
    }

    private static VoiceDraft Create(Capture capture, Func<ReadOnlyMemory<float>, CancellationToken, Task<string>> recognize) =>
        new(new VoiceSession(() => capture, recognize), "Участник А", "Старый текст");
    private static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Capture : IVoiceCapture
    {
        internal Task Start = Task.CompletedTask;
        internal float[] Pcm = [.25f, .5f];
        internal bool Disposed;
        internal int Finishes;
        public TimeSpan Elapsed { get; set; }
        public bool LimitReached { get; set; }
        public Task StartAsync(CancellationToken token) => Start;
        public Task<float[]> FinishAsync(CancellationToken token) { Finishes++; return Task.FromResult(Pcm); }
        public void Cancel() { }
        public void Dispose() => Disposed = true;
    }
}
