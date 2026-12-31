using Nrtk;
using System.Text;
using System.Text.Json;

if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: VoiceSmoke <native-directory> <model-directory> <mono-float32-16000.wav>");
    return 2;
}
float[]? pcm = null;
try
{
    using var input = new BinaryReader(File.OpenRead(args[2]));
    string Tag() => Encoding.ASCII.GetString(input.ReadBytes(4));
    if (Tag() != "RIFF") throw new InvalidDataException("Expected RIFF WAV");
    input.ReadUInt32();
    if (Tag() != "WAVE") throw new InvalidDataException("Expected WAV");
    bool format = false;
    while (input.BaseStream.Position + 8 <= input.BaseStream.Length)
    {
        string tag = Tag();
        uint bytes = input.ReadUInt32();
        long end = checked(input.BaseStream.Position + bytes);
        if (end > input.BaseStream.Length) throw new InvalidDataException("Truncated WAV");
        if (tag == "fmt " && bytes >= 16)
        {
            format = input.ReadUInt16() == 3 && input.ReadUInt16() == 1 && input.ReadUInt32() == 16000;
            input.ReadUInt32(); input.ReadUInt16();
            format &= input.ReadUInt16() == 32;
        }
        if (tag == "data")
        {
            if (!format || bytes % 4 != 0 || bytes > 120 * 16000 * 4) throw new InvalidDataException("Expected at most 2 minutes of mono float32 at 16 kHz");
            pcm = new float[bytes / 4];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = input.ReadSingle();
            break;
        }
        input.BaseStream.Position = end + bytes % 2;
    }
    if (pcm == null) throw new InvalidDataException("No WAV audio");
    var recognizer = new TinyAsrRecognizer(new VoiceAssets(Path.GetFullPath(args[0]), Path.GetFullPath(args[1])));
    string text = await recognizer.RecognizeAsync(pcm);
    Console.WriteLine(JsonSerializer.Serialize(new { seconds = pcm.Length / 16000.0, text }));
    return 0;
}
catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
finally { if (pcm != null) Array.Clear(pcm); }
