using System.Runtime.InteropServices;
using Nrtk;

if (args.Length != 1) throw new ArgumentException("Pass a private directory containing the compiled StartupFake library");
string directory = Path.GetFullPath(args[0]);
nint library = NativeLibrary.Load(Path.Combine(directory, "libnrtk_capture.dylib"));
T Bind<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
var guard = Bind<Read>("nrtk_startup_fake_guard");
// Fail before StartAsync if someone points this check at a real capture library.
if (guard() != 0x4e52544b) throw new InvalidOperationException("Synthetic-only native guard missing");
var prepare = Bind<Prepare>("nrtk_startup_prepare");
var entered = Bind<Read>("nrtk_startup_wait_entered");
var poll = Bind<Read>("nrtk_startup_wait_poll");
var status = Bind<Read>("nrtk_startup_first_status");
var release = Bind<Command>("nrtk_startup_release");
var flush = Bind<Command>("nrtk_startup_flush");
var timer = Bind<Read>("nrtk_startup_timer");
var stopped = Bind<Read>("nrtk_startup_stopped");
var removed = Bind<Read>("nrtk_startup_removed");
var permissions = Bind<Read>("nrtk_startup_permission_requests");
var assets = new VoiceAssets(directory, directory);

async Task PendingStartup(Task start)
{
    if (await Task.Run(() => entered()) != 1 || await Task.Run(() => poll()) != 1)
        throw new Exception("Fake engine or actual managed native poll did not arrive");
    if (status() == 1)
    {
        // Deterministically observe the old defect while the engine is still blocked.
        await start.WaitAsync(TimeSpan.FromSeconds(5));
        throw new Exception("REGRESSION: managed StartAsync completed before engine startup succeeded (first native poll=Recording)");
    }
    if (status() != 0 || start.IsCompleted) throw new Exception("Startup was not pending during the controlled engine delay");
}
void Cleanup()
{
    flush();
    if (timer() != 0 || stopped() != 1 || removed() != 1 || permissions() != 0)
        throw new Exception("Engine/tap/timer cleanup or synthetic permission guard failed");
}

try
{
    prepare(0);
    using (var session = new VoiceSession(assets))
    {
        Task start = session.StartAsync();
        try { await PendingStartup(start); }
        finally { release(); }
        try { await start.WaitAsync(TimeSpan.FromSeconds(5)); throw new Exception("Delayed startup failure accepted"); }
        catch (VoiceException error) when (error.Message.Contains("Не удалось начать запись")) { }
    }
    Cleanup();
    Console.WriteLine("DELAYED_FAILURE_AFTER_MANAGED_POLL_PASS");

    prepare(1);
    using (var session = new VoiceSession(assets))
    {
        Task start = session.StartAsync();
        try { await PendingStartup(start); session.Cancel(); }
        finally { release(); }
        try { await start.WaitAsync(TimeSpan.FromSeconds(5)); throw new Exception("Cancelled startup completed"); }
        catch (OperationCanceledException) { }
    }
    Cleanup();
    Console.WriteLine("CANCEL_DURING_DELAYED_SUCCESS_PASS");

    prepare(1);
    using (var session = new VoiceSession(assets))
    {
        Task start = session.StartAsync();
        try { await PendingStartup(start); }
        finally { release(); }
        await start.WaitAsync(TimeSpan.FromSeconds(5));
        if (timer() != 1) throw new Exception("Successful startup did not arm the recording limit");
        session.Cancel();
    }
    Cleanup();
    Console.WriteLine("SUCCESS_ARMS_LIMIT_AND_CANCEL_CLEANS_UP_PASS");
    Console.WriteLine("SYNTHETIC_ONLY_NO_DEVICE_OR_PERMISSION_API_PASS");
    return 0;
}
catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }

[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Read();
[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Command();
[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Prepare(int success);
