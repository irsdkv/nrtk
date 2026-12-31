namespace Nrtk;

static class VoiceChecks
{
    public static void Run()
    {
        var unavailable = new VoiceAssets("/unprepared/nrtk-voice", "/unprepared/nrtk-voice");
        var recognizer = new TinyAsrRecognizer(unavailable); // Inert; opening the game needs no model.
        Check.That(recognizer.RecognizeAsync(ReadOnlyMemory<float>.Empty).GetAwaiter().GetResult() == "",
            "Empty input has no invented transcript and needs no model");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { recognizer.RecognizeAsync(new float[16000], cancelled.Token).GetAwaiter().GetResult(); throw new Exception("Cancelled recognition ran"); }
        catch (OperationCanceledException) { }
        try { recognizer.RecognizeAsync(new float[] { float.NaN }).GetAwaiter().GetResult(); throw new Exception("Invalid PCM accepted"); }
        catch (VoiceException e) { Check.That(e.Message.Contains("звук"), "Invalid input has recoverable feedback"); }
        try { recognizer.RecognizeAsync(new float[16000]).GetAwaiter().GetResult(); throw new Exception("Missing model accepted"); }
        catch (VoiceException e) { Check.That(e.Message.Contains("вручную"), "Unavailable voice preserves typed fallback"); }
        var source = VoiceAssets.FromApplication("/game/App", "/tools/Godot.app/Contents/MacOS/Godot", false);
        var bundle = VoiceAssets.FromApplication("/unrelated", "/game/NRTK.app/Contents/MacOS/NRTK", true);
        Check.That(source.NativeDirectory == "/game/App/VoiceData", "Source assets have one fixed location");
        Check.That(bundle.NativeDirectory == "/game/NRTK.app/Contents/Frameworks" &&
            bundle.ModelDirectory == "/game/NRTK.app/Contents/Resources/Voice", "Export uses bundle assets outside PCK");
    }
}
