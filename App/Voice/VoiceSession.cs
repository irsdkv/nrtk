namespace Nrtk;

/// <summary>A single input field owns this session and cancels it before changing target or leaving.</summary>
public sealed class VoiceSession : IDisposable
{
    private readonly Func<IVoiceCapture> createCapture;
    private readonly Func<ReadOnlyMemory<float>, CancellationToken, Task<string>> recognize;
    private readonly object sync = new();
    private Operation? active;
    private bool disposed;
    private TimeSpan elapsed;
    private bool limited;

    public TimeSpan MaximumDuration => TimeSpan.FromMinutes(2);
    public TimeSpan Elapsed { get { lock (sync) return active?.Capture.Elapsed ?? elapsed; } }
    public bool LimitReached { get { lock (sync) return active?.Capture.LimitReached ?? limited; } }

    public VoiceSession(VoiceAssets assets) : this(() => new MacVoiceCapture(assets), new TinyAsrRecognizer(assets).RecognizeAsync) { }
    internal VoiceSession(Func<IVoiceCapture> createCapture,
        Func<ReadOnlyMemory<float>, CancellationToken, Task<string>> recognize)
    {
        this.createCapture = createCapture;
        this.recognize = recognize;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        Operation current;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (active != null) throw new VoiceException("Запись уже открыта. Завершите или отмените её.");
            cancellationToken.ThrowIfCancellationRequested();
            current = new(createCapture(), cancellationToken);
            active = current;
            elapsed = TimeSpan.Zero;
            limited = false;
        }
        try
        {
            await current.Capture.StartAsync(current.Token).ConfigureAwait(false);
            current.Token.ThrowIfCancellationRequested();
            lock (sync)
            {
                if (active != current || disposed) throw new OperationCanceledException(current.Token);
                current.Started = true;
            }
        }
        catch
        {
            bool cancelled = current.Token.IsCancellationRequested;
            End(current);
            if (cancelled) throw new OperationCanceledException(current.Token);
            throw;
        }
    }

    public async Task<string> FinishAsync(CancellationToken cancellationToken = default)
    {
        Operation current;
        CancellationTokenSource finishing;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            current = active ?? throw new VoiceException("Сначала начните запись или введите текст вручную.");
            if (!current.Started) throw new VoiceException("Дождитесь начала записи и разрешения микрофона.");
            if (current.Finishing) throw new VoiceException("Запись уже обрабатывается. Дождитесь текста или отмените ввод.");
            // Register before releasing the lock: Cancel may dispose the operation's source.
            finishing = CancellationTokenSource.CreateLinkedTokenSource(current.Token, cancellationToken);
            current.Finishing = true;
        }
        using var linked = finishing;
        using var stopOnCancel = linked.Token.Register(current.Capture.Cancel);
        float[]? pcm = null;
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            pcm = await current.Capture.FinishAsync(linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            string text = await recognize(pcm, linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            lock (sync)
                if (active != current || disposed) throw new OperationCanceledException(linked.Token);
            return text;
        }
        catch when (linked.IsCancellationRequested) { throw new OperationCanceledException(linked.Token); }
        finally
        {
            if (pcm != null) Array.Clear(pcm);
            End(current);
        }
    }

    private void End(Operation current)
    {
        lock (sync)
        {
            if (active == current)
            {
                elapsed = current.Capture.Elapsed;
                limited = current.Capture.LimitReached;
                active = null;
            }
        }
        current.Close();
    }
    public void Cancel()
    {
        Operation? current;
        lock (sync) { current = active; active = null; }
        current?.Close();
    }
    public void Dispose()
    {
        lock (sync) { if (disposed) return; disposed = true; }
        Cancel();
    }

    private sealed class Operation
    {
        internal readonly IVoiceCapture Capture;
        internal readonly CancellationToken Token;
        private readonly CancellationTokenSource cancellation;
        private readonly CancellationTokenRegistration registration;
        internal bool Started, Finishing;
        private int closed;
        internal Operation(IVoiceCapture capture, CancellationToken token)
        {
            Capture = capture;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            Token = cancellation.Token;
            registration = Token.Register(capture.Cancel);
        }
        internal void Close()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            cancellation.Cancel();
            registration.Unregister();
            Capture.Dispose();
            cancellation.Dispose();
        }
    }
}
