using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Nrtk;

/// <summary>Offline Russian transcription. Input is mono float32 at 16 kHz and stays owned by the caller.</summary>
public sealed class TinyAsrRecognizer(VoiceAssets assets)
{
    public Task<string> RecognizeAsync(ReadOnlyMemory<float> pcm, CancellationToken cancellationToken = default) =>
        Task.Run(() => Recognize(pcm, cancellationToken), cancellationToken);

    private string Recognize(ReadOnlyMemory<float> pcm, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        foreach (float sample in pcm.Span)
            if (!float.IsFinite(sample) || sample < -1 || sample > 1)
                throw new VoiceException("Не удалось прочитать звук. Повторите запись или введите текст вручную.");
        if (pcm.IsEmpty) return "";
        assets.Require();
        try
        {
            using var api = new Api(assets.Library("libtinyasr.dylib"));
            if (api.Version() != 10) throw new VoiceException("Версия библиотеки распознавания не подходит. Подготовьте голосовой ввод заново.");
            var error = new byte[1024];
            nint model = api.Load(assets.Model("en-ru-uk.tzf"), assets.Model("silero_vad.onnx"), error, (nuint)error.Length);
            if (model == 0) throw new VoiceException("Не удалось открыть локальную модель. Подготовьте голосовой ввод заново.");
            try
            {
                token.ThrowIfCancellationRequested();
                api.Threads(model, 4);
                nint file = api.New(model, "ru", 4, error, (nuint)error.Length);
                if (file == 0) throw new VoiceException("Локальная модель не поддерживает русский язык. Подготовьте голосовой ввод заново.");
                try
                {
                    var text = new StringBuilder();
                    void Drain()
                    {
                        nint piece;
                        while ((piece = api.Next(file)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            using var json = JsonDocument.Parse(Marshal.PtrToStringUTF8(piece)!);
                            foreach (var word in json.RootElement.EnumerateArray())
                            {
                                bool join = word.TryGetProperty("join", out var value) && value.GetBoolean();
                                if (text.Length != 0 && !join) text.Append(' ');
                                text.Append(word.GetProperty("text").GetString());
                            }
                        }
                    }
                    // Context around a manually stopped recording helps preserve short utterances.
                    api.Push(file, new float[4000], 4000);
                    for (int offset = 0; offset < pcm.Length; offset += 16000)
                    {
                        token.ThrowIfCancellationRequested();
                        float[] chunk = pcm.Slice(offset, Math.Min(16000, pcm.Length - offset)).ToArray();
                        try { api.Push(file, chunk, (nuint)chunk.Length); Drain(); }
                        finally { Array.Clear(chunk); }
                    }
                    token.ThrowIfCancellationRequested();
                    api.Push(file, new float[12800], 12800);
                    api.Finish(file);
                    Drain();
                    token.ThrowIfCancellationRequested();
                    return text.ToString();
                }
                finally { api.FreeFile(file); }
            }
            finally { api.FreeModel(model); }
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new VoiceException("Не удалось загрузить библиотеку распознавания. Можно ввести текст вручную или подготовить голосовой ввод заново.", error);
        }
    }

    private sealed class Api : IDisposable
    {
        private readonly nint library;
        internal readonly VersionFn Version;
        internal readonly LoadFn Load;
        internal readonly ThreadsFn Threads;
        internal readonly NewFn New;
        internal readonly PushFn Push;
        internal readonly ObjectFn Finish, FreeFile, FreeModel;
        internal readonly NextFn Next;

        internal Api(string path)
        {
            library = NativeLibrary.Load(Path.GetFullPath(path));
            try
            {
                Version = Bind<VersionFn>("tinyasr_version"); Load = Bind<LoadFn>("tinyasr_load_file");
                Threads = Bind<ThreadsFn>("tinyasr_set_threads"); New = Bind<NewFn>("tinyasr_file_new");
                Push = Bind<PushFn>("tinyasr_file_push"); Finish = Bind<ObjectFn>("tinyasr_file_finish");
                Next = Bind<NextFn>("tinyasr_file_next"); FreeFile = Bind<ObjectFn>("tinyasr_file_free");
                FreeModel = Bind<ObjectFn>("tinyasr_free");
            }
            catch { NativeLibrary.Free(library); throw; }
        }
        private T Bind<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
        public void Dispose() => NativeLibrary.Free(library);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint VersionFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint LoadFn(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string asr, [MarshalAs(UnmanagedType.LPUTF8Str)] string vad,
        [Out] byte[] error, nuint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ThreadsFn(nint model, uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint NewFn(nint model,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string language, uint beam, [Out] byte[] error, nuint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PushFn(nint file, [In] float[] pcm, nuint samples);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ObjectFn(nint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint NextFn(nint file);
}
