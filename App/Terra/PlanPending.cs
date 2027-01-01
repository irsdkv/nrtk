using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web;

namespace Nrtk;

internal sealed class PlanPending(string host, string? registration, string? clientId, string? subject,
    Uri redirect, bool enablePlan, DateTimeOffset now)
{
    internal string Host { get; } = host;
    internal string? Registration { get; } = registration;
    internal string? ClientId { get; } = clientId;
    internal string? Subject { get; } = subject;
    internal Uri Redirect { get; } = redirect;
    internal string State { get; } = Random(32);
    internal string Nonce { get; } = Random(32);
    internal string Verifier { get; } = Random(64);
    internal DateTimeOffset Expires { get; } = now.AddMinutes(15);
    int consumed;
    static string Random(int count) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(count)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    internal Uri Authorization
    {
        get
        {
            var query = new Dictionary<string, string> { ["client_id"] = ClientId ?? "dynamic_agent_client",
                ["ext_agent_host_id"] = Host, ["response_type"] = "code", ["redirect_uri"] = Redirect.AbsoluteUri,
                ["scope"] = PlanOAuth.Scopes, ["resource"] = PlanOAuth.Resource, ["state"] = State, ["nonce"] = Nonce,
                ["code_challenge_method"] = "S256", ["code_challenge"] = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)))
                    .TrimEnd('=').Replace('+', '-').Replace('/', '_') };
            if (ClientId is null) query["agent_name_hint"] = "nrtk";
            if (enablePlan) query["prompt"] = "consent";
            // Optional ID-token hints stay out of system-browser process arguments.
            return new Uri(PlanOAuth.Authorize + "?" + string.Join("&", query.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))));
        }
    }

    internal (string Client, string Code) Complete(Uri callback, DateTimeOffset now)
    {
        if (now > Expires || callback.GetLeftPart(UriPartial.Path) != Redirect.AbsoluteUri || callback.Fragment.Length != 0)
            throw new InvalidOperationException("Адрес или срок ответа ChatGPT не соответствует входу.");
        var query = HttpUtility.ParseQueryString(callback.Query);
        string? One(string key)
        {
            var values = query.GetValues(key);
            if (values is { Length: > 1 }) throw new InvalidOperationException("Повторяющиеся параметры ответа ChatGPT.");
            return values?.SingleOrDefault();
        }
        string? state = One("state");
        if (state is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(State)))
            throw new InvalidOperationException("Ответ ChatGPT относится к другому входу.");
        if (Interlocked.Exchange(ref consumed, 1) != 0) throw new InvalidOperationException("Этот ответ ChatGPT уже использован.");
        string? issuer = One("iss");
        if (issuer is not null && issuer != PlanOAuth.Issuer) throw new InvalidOperationException("Неверный издатель ответа ChatGPT.");
        if (One("error") is not null) throw new PlanAuthException("Вход ChatGPT отменён или разрешение не предоставлено.");
        string? receivedClient = One("client_id");
        string? client = ClientId ?? receivedClient;
        if (string.IsNullOrEmpty(client) || client == "dynamic_agent_client" || client.Length > 256 ||
            client.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')) ||
            ClientId is not null && receivedClient is not null && ClientId != receivedClient)
            throw new InvalidOperationException("ChatGPT не подтвердил регистрацию НРТК.");
        string? code = One("code");
        if (string.IsNullOrEmpty(code)) throw new InvalidOperationException("В ответе ChatGPT нет кода входа.");
        return (client, code);
    }
}

internal sealed class PlanLoopback : IDisposable
{
    readonly HttpListener listener = new();
    internal Uri Redirect { get; }
    internal PlanLoopback()
    {
        for (int attempt = 0; ; attempt++)
        {
            int port = RandomNumberGenerator.GetInt32(49152, 65535);
            listener.Prefixes.Clear(); listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { listener.Start(); Redirect = new Uri($"http://127.0.0.1:{port}/auth/callback"); return; }
            catch (HttpListenerException) when (attempt < 15) { }
        }
    }

    internal async Task<Uri> Receive(PlanPending pending, CancellationToken token)
    {
        while (true)
        {
            var context = await listener.GetContextAsync().WaitAsync(token).ConfigureAwait(false);
            Uri? url = context.Request.Url;
            bool valid = context.Request.HttpMethod == "GET" && url is not null &&
                url.GetLeftPart(UriPartial.Path) == Redirect.AbsoluteUri && context.Request.RawUrl?.Length <= 8192 &&
                context.Request.RemoteEndPoint is { } remote && IPAddress.IsLoopback(remote.Address) &&
                context.Request.Headers["Host"] == Redirect.Authority;
            if (valid)
            {
                var state = HttpUtility.ParseQueryString(url!.Query).GetValues("state");
                valid = state is { Length: 1 } && state[0] == pending.State;
            }
            context.Response.StatusCode = valid ? 200 : 400;
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.Headers["Cache-Control"] = "no-store";
            var body = Encoding.UTF8.GetBytes(valid ? "Вернитесь в НРТК, чтобы завершить вход." : "Ответ не соответствует ожидаемому входу НРТК.");
            await context.Response.OutputStream.WriteAsync(body, token).ConfigureAwait(false);
            context.Response.Close();
            if (valid) return url!;
        }
    }
    public void Dispose() => listener.Close();
}
