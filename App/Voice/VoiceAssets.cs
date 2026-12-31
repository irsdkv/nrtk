using System.Runtime.InteropServices;

namespace Nrtk;

public sealed record VoiceAssets(string NativeDirectory, string ModelDirectory)
{
    public static VoiceAssets FromApplication(string projectDirectory, string executablePath, bool exported)
    {
        if (!exported)
        {
            string data = Path.Combine(Path.GetFullPath(projectDirectory), "VoiceData");
            return new(data, data);
        }
        string contents = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(executablePath)!, ".."));
        return new(Path.Combine(contents, "Frameworks"), Path.Combine(contents, "Resources", "Voice"));
    }

    internal string Library(string name) => Path.Combine(NativeDirectory, name);
    internal string Model(string name) => Path.Combine(ModelDirectory, name);

    internal void Require(bool capture = false)
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            throw new VoiceException("Голосовой ввод доступен в сборке для macOS на Apple Silicon. Можно ввести текст вручную.");
        string[] paths = [Library("libtinyasr.dylib"), Model("en-ru-uk.tzf"), Model("silero_vad.onnx")];
        if (paths.Any(path => !File.Exists(path)) || capture && !File.Exists(Library("libnrtk_capture.dylib")))
            throw new VoiceException("Голосовой ввод не подготовлен. Можно ввести текст вручную или подготовить локальную модель по Voice/README.md.");
    }
}

public sealed class VoiceException(string message, Exception? inner = null) : Exception(message, inner);
