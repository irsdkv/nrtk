using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Nrtk;

// Owned by NRTK, independently of game saves and settings.
internal sealed class PlanCredentials(string directory)
{
    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nrtk", "chatgpt-account");

    internal async Task<Lease> Lock(CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        RejectLink(directory);
        ProtectDirectory(directory);
        var path = Path.Combine(directory, "session.lock");
        while (true)
        {
            token.ThrowIfCancellationRequested();
            RejectLink(path);
            FileStream file;
            try { file = OpenPrivate(path, FileMode.OpenOrCreate, FileShare.None); }
            catch (IOException) { await Task.Delay(30, token).ConfigureAwait(false); continue; }
            try
            {
                var statePath = Path.Combine(directory, "sessions.json");
                RejectLink(statePath);
                PlanCredentialSet state;
                if (File.Exists(statePath))
                {
                    ProtectFile(statePath);
                    state = JsonSerializer.Deserialize<PlanCredentialSet>(await File.ReadAllTextAsync(statePath, token).ConfigureAwait(false))
                        ?? throw new IOException("Не удалось прочитать учётные записи НРТК.");
                }
                else state = new();
                var lease = new Lease(directory, file, state);
                if (state.Host.Length == 0) { state.Host = "urn:uuid:" + Guid.NewGuid(); lease.Save(); }
                return lease;
            }
            catch { file.Dispose(); throw; }
        }
    }

    static void RejectLink(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Хранилище учётной записи НРТК не может быть символической ссылкой.");
    }

    static FileStream OpenPrivate(string path, FileMode mode, FileShare share)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = share };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var file = new FileStream(path, options);
        try { ProtectFile(path); return file; }
        catch { file.Dispose(); throw; }
    }

    static void ProtectDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); return; }
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        var user = WindowsIdentity.GetCurrent().User ?? throw new IOException("Не определён владелец хранилища НРТК.");
        security.SetOwner(user);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(security);
    }

    static void ProtectFile(string path)
    {
        if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); return; }
        var security = new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        var user = WindowsIdentity.GetCurrent().User ?? throw new IOException("Не определён владелец хранилища НРТК.");
        security.SetOwner(user);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }

    internal sealed class Lease(string directory, FileStream file, PlanCredentialSet data) : IDisposable
    {
        internal PlanCredentialSet Data { get; } = data;
        internal void Save()
        {
            string target = Path.Combine(directory, "sessions.json"), temporary = Path.Combine(directory, ".session-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var output = OpenPrivate(temporary, FileMode.CreateNew, FileShare.None))
                { JsonSerializer.Serialize(output, Data); output.Flush(true); }
                RejectLink(target);
                File.Move(temporary, target, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        public void Dispose() => file.Dispose();
    }
}

internal sealed class PlanCredentialSet
{
    public string Host { get; set; } = "";
    public string? Active { get; set; }
    public List<PlanCredential> Accounts { get; set; } = [];
}

internal sealed class PlanCredential
{
    public string Registration { get; set; } = Guid.NewGuid().ToString("N");
    public string ClientId { get; set; } = "";
    public string Issuer { get; set; } = PlanOAuth.Issuer;
    public string Subject { get; set; } = "";
    public string Label { get; set; } = "";
    public string? AccessToken { get; set; }
    public string? RefreshToken { get; set; }
    public string? IdToken { get; set; }
    public string[] Scopes { get; set; } = [];
    public DateTimeOffset Expires { get; set; }
    public DateTimeOffset EarliestRefresh { get; set; }
    internal bool Connected => AccessToken is not null;
    internal bool PlanEnabled => Connected && Scopes.Contains("chatgpt.tokens.use.direct", StringComparer.Ordinal);
    internal void Clear() { AccessToken = RefreshToken = IdToken = null; Scopes = []; Expires = EarliestRefresh = default; }
}
