namespace Nrtk;

static class VoiceSessionChecks
{
    public static void Run() => RunAsync().GetAwaiter().GetResult();

    private static async Task RunAsync()
    {
        int created = 0;
        var first = new Capture { Start = Pending<bool>() };
        var second = new Capture();
        using (var session = new VoiceSession(() => ++created == 1 ? first : second,
            (pcm, token) => Task.FromResult("Проверенный черновик")))
        {
            Check.That(created == 0, "Opening input does not allocate capture or read models");
            Task start = session.StartAsync();
            Check.That(!start.IsCompleted, "Pending permission does not block ordinary input");
            string keyboardDraft = "Ручной текст";
            session.Cancel();
            Check.That(first.Disposed && first.Cancelled, "Leaving input cancels pending capture");
            await session.StartAsync();
            first.Start.SetResult(true); // An old authorization callback ignores cancellation deliberately.
            await Cancelled(start);
            string text = await session.FinishAsync();
            Check.That(text == "Проверенный черновик" && keyboardDraft == "Ручной текст",
                "Old callback cannot replace the new session or edit keyboard text");
            Check.That(second.Pcm.All(value => value == 0), "Owned recording is erased after recognition");
        }

        var pendingCopy = new Capture { Finish = Pending<float[]>() };
        using (var session = new VoiceSession(() => pendingCopy, (pcm, token) => Task.FromResult("late")))
        {
            await session.StartAsync();
            Task<string> finish = session.FinishAsync();
            session.Dispose();
            var latePcm = new float[] { .7f, .4f };
            pendingCopy.Finish.SetResult(latePcm);
            await Cancelled(finish);
            Check.That(latePcm.All(value => value == 0), "Late audio after disposal is erased and never transcribed");
        }

        var recognized = Pending<string>();
        var current = new Capture();
        using (var session = new VoiceSession(() => current, (pcm, token) => recognized.Task))
        {
            await session.StartAsync();
            Task<string> finish = session.FinishAsync();
            try { await session.FinishAsync(); throw new Exception("Duplicate finish accepted"); }
            catch (VoiceException) { }
            session.Cancel();
            recognized.SetResult("Поздний текст");
            await Cancelled(finish);
            Check.That(current.Pcm.All(value => value == 0), "Cancelled recognition releases recording");
        }

        var denied = new Capture { StartError = new VoiceException("Доступ к микрофону запрещён. Введите текст вручную.") };
        using (var session = new VoiceSession(() => denied, (pcm, token) => Task.FromResult("")))
        {
            try { await session.StartAsync(); throw new Exception("Denied recording accepted"); }
            catch (VoiceException error) { Check.That(error.Message.Contains("вручную"), "Denied permission keeps useful fallback"); }
            Check.That(denied.Disposed && denied.Cancelled, "Denied start cleans up capture");
        }

        var limit = new Capture { LimitReached = true, Elapsed = TimeSpan.FromMinutes(2) };
        using (var session = new VoiceSession(() => limit, (pcm, token) => Task.FromResult("Фрагмент")))
        {
            await session.StartAsync();
            Check.That(session.LimitReached && session.Elapsed == session.MaximumDuration, "UI can explain automatic stop");
            Check.That(await session.FinishAsync() == "Фрагмент" && session.LimitReached,
                "Limit preserves recorded fragment and visible completion reason");
        }

        var failure = new Capture();
        using (var session = new VoiceSession(() => failure, (pcm, token) => throw new VoiceException("Ошибка распознавания")))
        {
            await session.StartAsync();
            try { await session.FinishAsync(); throw new Exception("Recognizer error swallowed"); }
            catch (VoiceException) { }
            Check.That(failure.Disposed && failure.Pcm.All(value => value == 0), "Recognizer failure releases capture and recording");
        }

        using (var session = new VoiceSession(new VoiceAssets("/unprepared/voice", "/unprepared/voice")))
        {
            Check.That(session.Elapsed == TimeSpan.Zero, "Unprepared constructor is inert");
            try { await session.StartAsync(); throw new Exception("Unprepared microphone start accepted"); }
            catch (VoiceException error) { Check.That(error.Message.Contains("вручную"), "Absent assets fail before native capture"); }
            session.Cancel(); session.Dispose(); session.Dispose();
            try { await session.StartAsync(); throw new Exception("Disposed session restarted"); }
            catch (ObjectDisposedException) { }
        }
    }

    private static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task Cancelled(Task operation)
    {
        try { await operation; throw new Exception("Cancelled result escaped"); }
        catch (OperationCanceledException) { }
    }
    private sealed class Capture : IVoiceCapture
    {
        internal TaskCompletionSource<bool>? Start;
        internal TaskCompletionSource<float[]>? Finish;
        internal Exception? StartError;
        internal float[] Pcm = [.25f, .5f];
        internal bool Disposed, Cancelled;
        public TimeSpan Elapsed { get; set; }
        public bool LimitReached { get; set; }
        public Task StartAsync(CancellationToken token) => StartError != null ? Task.FromException(StartError) : Start?.Task ?? Task.CompletedTask;
        public Task<float[]> FinishAsync(CancellationToken token) => Finish?.Task ?? Task.FromResult(Pcm);
        public void Cancel() => Cancelled = true;
        public void Dispose() => Disposed = true;
    }
}
