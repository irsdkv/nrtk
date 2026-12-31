using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace Nrtk;

internal interface IVoiceCapture : IDisposable
{
    TimeSpan Elapsed { get; }
    bool LimitReached { get; }
    Task StartAsync(CancellationToken token);
    Task<float[]> FinishAsync(CancellationToken token);
    void Cancel();
}

internal sealed class MacVoiceCapture(VoiceAssets assets) : IVoiceCapture
{
    private readonly CancellationTokenSource lifetime = new();
    private CaptureHandle? handle;
    private bool disposed;
    private readonly object sync = new();
    private static readonly object nativeSync = new();
    private static Api? shared;

    public TimeSpan Elapsed => Read(api => TimeSpan.FromSeconds(Call(pointer => api.Elapsed(pointer))), TimeSpan.Zero);
    public bool LimitReached => Read(api => Call(pointer => api.Limited(pointer)) != 0, false);

    public async Task StartAsync(CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        try
        {
            await Task.Run(() =>
            {
                linked.Token.ThrowIfCancellationRequested();
                assets.Require(capture: true);
                Api api;
                lock (nativeSync) shared ??= new Api(assets.Library("libnrtk_capture.dylib"));
                api = shared;
                var created = new CaptureHandle(api.New(), api);
                if (created.IsInvalid) throw new VoiceException("Не удалось подготовить запись. Можно ввести текст вручную.");
                lock (sync)
                {
                    if (disposed || linked.IsCancellationRequested) { created.Dispose(); linked.Token.ThrowIfCancellationRequested(); throw new ObjectDisposedException(nameof(MacVoiceCapture)); }
                    handle = created;
                }
                Call(pointer => { api.Start(pointer); return 0; });
            }, linked.Token).ConfigureAwait(false);
            await WaitAsync(starting: true, linked.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new VoiceException("Не удалось загрузить запись микрофона. Подготовьте голосовой ввод заново или введите текст вручную.", error);
        }
    }

    public async Task<float[]> FinishAsync(CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        linked.Token.ThrowIfCancellationRequested();
        Call(pointer => { shared!.Finish(pointer); return 0; });
        await WaitAsync(starting: false, linked.Token).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            linked.Token.ThrowIfCancellationRequested();
            nuint count = Call(pointer => shared!.Copy(pointer, null, 0));
            if (count > 120 * 16000) throw new VoiceException("Запись слишком длинная. Введите текст вручную или запишите короткий фрагмент.");
            float[] pcm = new float[(int)count];
            try
            {
                Call(pointer => shared!.Copy(pointer, pcm, count));
                linked.Token.ThrowIfCancellationRequested();
                return pcm;
            }
            catch { Array.Clear(pcm); throw; }
        }, linked.Token).ConfigureAwait(false);
    }

    private async Task WaitAsync(bool starting, CancellationToken token)
    {
        for (;;)
        {
            token.ThrowIfCancellationRequested();
            int state = Call(pointer => shared!.Status(pointer));
            if (state == 4) throw new OperationCanceledException(token);
            if (state == 3)
            {
                byte[] error = new byte[2048];
                Call(pointer => { shared!.Error(pointer, error, (nuint)error.Length); return 0; });
                throw new VoiceException(Encoding.UTF8.GetString(error).TrimEnd('\0'));
            }
            if (starting && state is 1 or 2 || !starting && state == 2) return;
            await Task.Delay(25, token).ConfigureAwait(false);
        }
    }

    private T Call<T>(Func<nint, T> action)
    {
        CaptureHandle owned;
        lock (sync) owned = handle ?? throw new ObjectDisposedException(nameof(MacVoiceCapture));
        bool held = false;
        try { owned.DangerousAddRef(ref held); return action(owned.DangerousGetHandle()); }
        finally { if (held) owned.DangerousRelease(); }
    }
    private T Read<T>(Func<Api, T> read, T absent)
    {
        try { return shared == null || handle == null ? absent : read(shared); }
        catch (ObjectDisposedException) { return absent; }
    }
    public void Cancel()
    {
        lifetime.Cancel();
        try { if (handle != null) Call(pointer => { shared!.Cancel(pointer); return 0; }); }
        catch (ObjectDisposedException) { }
    }
    public void Dispose()
    {
        lock (sync) { if (disposed) return; disposed = true; }
        Cancel();
        CaptureHandle? owned;
        lock (sync) { owned = handle; handle = null; }
        owned?.Dispose();
        // Active awaits may still read this token. It owns no OS device or audio buffer.
    }

    private sealed class CaptureHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private readonly Api api;
        internal CaptureHandle(nint pointer, Api api) : base(true) { this.api = api; SetHandle(pointer); }
        protected override bool ReleaseHandle() { api.Free(handle); return true; }
    }

    private sealed class Api
    {
        internal readonly NewFn New;
        internal readonly ObjectFn Start, Finish, Cancel, Free;
        internal readonly StatusFn Status, Limited;
        internal readonly ElapsedFn Elapsed;
        internal readonly CopyFn Copy;
        internal readonly ErrorFn Error;
        internal Api(string path)
        {
            nint library = NativeLibrary.Load(Path.GetFullPath(path));
            T Bind<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
            try
            {
                New = Bind<NewFn>("nrtk_capture_new"); Start = Bind<ObjectFn>("nrtk_capture_start");
                Finish = Bind<ObjectFn>("nrtk_capture_finish"); Cancel = Bind<ObjectFn>("nrtk_capture_cancel");
                Free = Bind<ObjectFn>("nrtk_capture_free"); Status = Bind<StatusFn>("nrtk_capture_status");
                Limited = Bind<StatusFn>("nrtk_capture_limited"); Elapsed = Bind<ElapsedFn>("nrtk_capture_elapsed");
                Copy = Bind<CopyFn>("nrtk_capture_copy"); Error = Bind<ErrorFn>("nrtk_capture_error");
            }
            catch { NativeLibrary.Free(library); throw; }
            // Keep this known library loaded: a cancelled OS authorization callback may arrive later.
        }
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint NewFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ObjectFn(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StatusFn(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate double ElapsedFn(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nuint CopyFn(nint handle, [Out] float[]? output, nuint capacity);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ErrorFn(nint handle, [Out] byte[] output, nuint capacity);
}
