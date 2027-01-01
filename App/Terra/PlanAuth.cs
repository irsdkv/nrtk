using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nrtk;

internal sealed class PlanAccount(string registration, string label, bool connected, bool planEnabled, bool active)
{
    public string Registration { get; } = registration;
    public string Label { get; } = label;
    public bool Connected { get; } = connected;
    public bool PlanEnabled { get; } = planEnabled;
    public bool Active { get; } = active;
    public override string ToString() => "ChatGPT account";
}

internal sealed class PlanAccess(string token, string clientId)
{
    [JsonIgnore] public string Token { get; } = token;
    [JsonIgnore] public string ClientId { get; } = clientId;
    public override string ToString() => "ChatGPT access (redacted)";
}

internal sealed record PlanSignOut(bool RemoteRevocationConfirmed);

internal sealed class PlanSession(PlanAuth auth, string registration)
{
    public string Registration { get; } = registration;
    public Task<PlanAccess> Access(CancellationToken token = default) => auth.Access(Registration, token);
    public override string ToString() => "ChatGPT session";
}

internal sealed class PlanAuth
{
    public static PlanAuth Shared { get; } = new(PlanCredentials.DefaultDirectory,
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 1024 * 1024 });
    readonly PlanCredentials store;
    readonly PlanOAuth oauth;
    readonly PlanIdentity identity;
    readonly TimeProvider clock;

    internal PlanAuth(string directory, HttpClient http, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        store = new(directory); oauth = new(http); identity = new(http, this.clock);
    }

    static PlanAccount Describe(PlanCredential account, string? active) => new(account.Registration,
        account.Label + " · " + account.Registration[..6], account.Connected, account.PlanEnabled, account.Registration == active);
    static PlanCredential Find(PlanCredentialSet state, string registration) =>
        state.Accounts.SingleOrDefault(a => a.Registration == registration)
        ?? throw new InvalidOperationException("Учётная запись ChatGPT не найдена. Выполните вход в НРТК.");

    public async Task<IReadOnlyList<PlanAccount>> Accounts(CancellationToken token = default)
    {
        using var lease = await store.Lock(token).ConfigureAwait(false);
        return lease.Data.Accounts.Select(a => Describe(a, lease.Data.Active)).ToArray();
    }

    public async Task<PlanAccount> Use(string registration, CancellationToken token = default)
    {
        using var lease = await store.Lock(token).ConfigureAwait(false);
        var account = Find(lease.Data, registration);
        lease.Data.Active = registration; lease.Save();
        return Describe(account, registration);
    }

    public PlanSession Bind(string registration) => new(this, registration);

    internal async Task<PlanPending> Prepare(string? registration, Uri redirect, bool enablePlan, CancellationToken token)
    {
        using var lease = await store.Lock(token).ConfigureAwait(false);
        var account = registration is null ? null : Find(lease.Data, registration);
        return new(lease.Data.Host, registration, account?.ClientId, account?.Subject, redirect, enablePlan, clock.GetUtcNow());
    }

    public async Task<PlanAccount> SignIn(string? registration, Func<Uri, CancellationToken, Task> openBrowser,
        bool enablePlan = false, CancellationToken token = default)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromMinutes(15));
        using var listener = new PlanLoopback();
        var pending = await Prepare(registration, listener.Redirect, enablePlan, lifetime.Token).ConfigureAwait(false);
        for (int attempt = 0; ; attempt++)
        {
            await openBrowser(pending.Authorization, lifetime.Token).ConfigureAwait(false);
            var callback = await listener.Receive(pending, lifetime.Token).ConfigureAwait(false);
            try { return await Complete(pending, callback, lifetime.Token).ConfigureAwait(false); }
            catch (PlanAuthException ex) when (ex.Code == "invalid_grant" && attempt == 0)
            {
                // A consumed/expired code must never be replayed. Preserve the issued registration
                // only within this fresh authorization attempt until its identity is verified.
                string client = System.Web.HttpUtility.ParseQueryString(callback.Query)["client_id"] ?? pending.ClientId!;
                pending = new(pending.Host, registration, client, pending.Subject, listener.Redirect, enablePlan, clock.GetUtcNow());
            }
        }
    }

    internal async Task<PlanAccount> Complete(PlanPending pending, Uri callback, CancellationToken token)
    {
        var (client, code) = pending.Complete(callback, clock.GetUtcNow());
        var result = await oauth.Exchange(new() { ["grant_type"] = "authorization_code", ["client_id"] = client,
            ["code"] = code, ["code_verifier"] = pending.Verifier, ["redirect_uri"] = pending.Redirect.AbsoluteUri,
            ["resource"] = PlanOAuth.Resource }, token).ConfigureAwait(false);
        string idToken = Required(result, "id_token");
        var verified = await identity.Validate(idToken, client, pending.Nonce, token).ConfigureAwait(false);
        if (pending.Subject is not null && pending.Subject != verified.Subject)
            throw new InvalidOperationException("Выбран другой аккаунт ChatGPT. Исходная учётная запись НРТК сохранена.");
        using var lease = await store.Lock(token).ConfigureAwait(false);
        if (lease.Data.Host != pending.Host) throw new InvalidOperationException("Хранилище НРТК изменилось во время входа.");
        var account = pending.Registration is null ? new PlanCredential { ClientId = client, Subject = verified.Subject } : Find(lease.Data, pending.Registration);
        if (account.ClientId != client || account.Subject != verified.Subject)
            throw new InvalidOperationException("Ответ ChatGPT не соответствует выбранной учётной записи.");
        verified.TryGetPayloadValue<string>("email", out var email);
        verified.TryGetPayloadValue<string>("name", out var name);
        account.Label = string.IsNullOrWhiteSpace(email) ? string.IsNullOrWhiteSpace(name) ? "ChatGPT" : name : email;
        Update(account, result, idToken, true);
        if (pending.Registration is null) lease.Data.Accounts.Add(account);
        lease.Data.Active = account.Registration; lease.Save();
        return Describe(account, lease.Data.Active);
    }

    internal async Task<PlanAccess> Access(string registration, CancellationToken token)
    {
        // The lock covers the read, refresh and atomic replacement. Separate processes cannot
        // race the rotating refresh token; selecting another account cannot rebind this game.
        using var lease = await store.Lock(token).ConfigureAwait(false);
        var account = Find(lease.Data, registration);
        if (!account.Connected) throw new InvalidOperationException("Выполните вход в выбранную учётную запись ChatGPT в НРТК.");
        if (!account.PlanEnabled) throw new InvalidOperationException("Разрешите НРТК использовать план ChatGPT в настройках входа.");
        DateTimeOffset now = clock.GetUtcNow();
        if (account.Expires <= now.AddMinutes(1) && now >= account.EarliestRefresh)
        {
            if (account.RefreshToken is null) throw new InvalidOperationException("Сеанс ChatGPT истёк. Повторите вход в НРТК.");
            try
            {
                var result = await oauth.Exchange(new() { ["grant_type"] = "refresh_token", ["client_id"] = account.ClientId,
                    ["refresh_token"] = account.RefreshToken, ["resource"] = PlanOAuth.Resource }, token).ConfigureAwait(false);
                string? idToken = result.TryGetProperty("id_token", out var id) ? id.GetString() : null;
                if (idToken is not null)
                {
                    var verified = await identity.Validate(idToken, account.ClientId, null, token).ConfigureAwait(false);
                    if (verified.Subject != account.Subject) throw new InvalidOperationException("ChatGPT изменил личность сеанса. Повторите вход.");
                }
                Update(account, result, idToken, false); lease.Save();
            }
            catch (PlanAuthException ex) when (ex.UnusableRefresh)
            { account.Clear(); lease.Save(); throw new InvalidOperationException("Сеанс ChatGPT завершён. Повторите вход в НРТК."); }
        }
        if (account.Expires <= clock.GetUtcNow()) throw new InvalidOperationException("Доступ ChatGPT истёк. Повторите попытку позже или выполните вход.");
        if (!account.PlanEnabled) throw new InvalidOperationException("Разрешение использовать план ChatGPT отозвано. Повторите вход.");
        return new(account.AccessToken!, account.ClientId);
    }

    void Update(PlanCredential account, JsonElement result, string? idToken, bool initial)
    {
        string access = Required(result, "access_token");
        if (!string.Equals(Required(result, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase) ||
            !result.TryGetProperty("expires_in", out var seconds) || !seconds.TryGetInt32(out int expires) || expires <= 0)
            throw new InvalidOperationException("ChatGPT вернул неполные сведения о сроке доступа.");
        string? refresh = result.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
        string[] scopes = result.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.String
            ? scope.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries) : initial ? [] : account.Scopes;
        if (scopes.Contains("offline_access", StringComparer.Ordinal) && string.IsNullOrEmpty(refresh))
            throw new InvalidOperationException("ChatGPT не вернул обновляемый сеанс. Повторите вход.");
        DateTimeOffset earliest = default;
        if (result.TryGetProperty("earliest_refresh_at", out var earliestValue) && earliestValue.TryGetInt64(out long unix))
            earliest = DateTimeOffset.FromUnixTimeSeconds(unix);
        // Parse/validate first, then replace the complete rotating token set together.
        account.AccessToken = access; account.RefreshToken = refresh ?? (initial ? null : account.RefreshToken);
        account.IdToken = idToken ?? account.IdToken; account.Scopes = scopes;
        account.Expires = clock.GetUtcNow().AddSeconds(expires); account.EarliestRefresh = earliest;
    }

    static string Required(JsonElement result, string key) => result.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(value.GetString()) ? value.GetString()!
        : throw new InvalidOperationException("ChatGPT вернул неполные сведения о доступе.");

    public async Task<PlanSignOut> SignOut(string registration, CancellationToken token = default)
    {
        using var lease = await store.Lock(token).ConfigureAwait(false);
        var account = Find(lease.Data, registration);
        bool confirmed = account.RefreshToken is null;
        try
        {
            if (account.RefreshToken is not null)
                confirmed = await oauth.Revoke(account.ClientId, account.RefreshToken, token).ConfigureAwait(false);
        }
        finally { account.Clear(); lease.Save(); }
        return new(confirmed);
    }
}
