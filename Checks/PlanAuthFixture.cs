using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Nrtk;

internal sealed class PlanAuthFixture : HttpMessageHandler
{
    internal static readonly Uri Redirect = new("http://127.0.0.1:54421/auth/callback");
    readonly RSA rsa = RSA.Create(2048);
    readonly HttpClient http;
    internal string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("nrtk-synthetic-auth-").FullName;
    internal PlanTestClock Clock { get; } = new();
    internal PlanAuth Auth { get; }
    internal string Nonce = "", Subject = "synthetic-first", Mode = "initial";
    internal string? Fault;
    internal bool MalformedMetadata;
    internal int RevokeFailures, RevokeCalls, TokenCalls, RefreshCalls;
    internal System.Collections.Specialized.NameValueCollection? LastForm;
    internal PlanAuthFixture() { http = new(this); Auth = NewAuth(); }
    internal PlanAuth NewAuth() => new(Directory, http, Clock);
    internal Uri Callback(PlanPending p, string client) => new(p.Redirect + "?state=" + p.State + "&code=synthetic-code&client_id=" + client);
    internal async Task<PlanAccount> SignIn(string client, string? scopes = null)
    {
        var p = await Auth.Prepare(null, Redirect, false, default); Nonce = p.Nonce;
        GrantedScopes = scopes ?? PlanOAuth.Scopes;
        try { return await Auth.Complete(p, Callback(p, client), default); }
        finally { GrantedScopes = PlanOAuth.Scopes; }
    }
    string GrantedScopes = PlanOAuth.Scopes;
    string Id(string client)
    {
        var key = new RsaSecurityKey(rsa) { KeyId = "synthetic-key" };
        using var other = RSA.Create(2048);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Fault == "issuer" ? "https://synthetic.invalid" : PlanOAuth.Issuer,
            Audience = Fault == "audience" ? "oaiapp_wrong" : client,
            NotBefore = Clock.GetUtcNow().AddHours(-2).UtcDateTime,
            Expires = Clock.GetUtcNow().AddHours(Fault == "expired" ? -1 : 1).UtcDateTime,
            Claims = new Dictionary<string, object> { ["sub"] = Fault == "subject" ? "synthetic-wrong" : Subject,
                ["nonce"] = Fault == "nonce" ? "wrong" : Nonce, ["email"] = "synthetic@example.invalid" },
            SigningCredentials = Fault == "algorithm" ? new SigningCredentials(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)), SecurityAlgorithms.HmacSha256)
                : new SigningCredentials(Fault == "signature" ? new RsaSecurityKey(other) { KeyId = "synthetic-key" } : key, SecurityAlgorithms.RsaSha256)
        });
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        object body;
        HttpStatusCode status = HttpStatusCode.OK;
        if (request.RequestUri!.AbsoluteUri == PlanOAuth.Jwks)
        {
            var key = rsa.ExportParameters(false);
            body = new { keys = new[] { new { kty = "RSA", kid = "synthetic-key", alg = "RS256", use = "sig",
                n = Base64UrlEncoder.Encode(key.Modulus!), e = Base64UrlEncoder.Encode(key.Exponent!) } } };
        }
        else if (request.RequestUri.AbsolutePath == "/.well-known/openid-configuration")
            body = MalformedMetadata ? new { revocation_endpoint = 12 } : (object)new { revocation_endpoint = PlanOAuth.Issuer + "/api/accounts/oauth/revoke" };
        else if (request.RequestUri.AbsolutePath.EndsWith("/revoke", StringComparison.Ordinal))
        {
            RevokeCalls++;
            if (RevokeFailures-- > 0) throw new HttpRequestException("Synthetic network failure");
            body = new { };
        }
        else
        {
            Check.That(request.RequestUri.AbsoluteUri == PlanOAuth.Token, "Fixture accepts only the official token endpoint.");
            LastForm = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
            TokenCalls++;
            if (LastForm["grant_type"] == "refresh_token")
            {
                RefreshCalls++; await Task.Delay(40, token);
                if (Mode is "temporary" or "invalid_grant")
                { status = Mode == "temporary" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.BadRequest; body = new { error = Mode }; }
                else body = new { access_token = "synthetic-rotated-access", refresh_token = "synthetic-rotated-refresh", token_type = "Bearer", expires_in = 3600 };
            }
            else body = new { access_token = "synthetic-access", refresh_token = "synthetic-refresh", id_token = Id(LastForm["client_id"]!),
                scope = GrantedScopes, token_type = "Bearer", expires_in = 3600 };
        }
        return new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { rsa.Dispose(); System.IO.Directory.Delete(Directory, true); }
        base.Dispose(disposing);
    }
}

internal sealed class PlanTestClock : TimeProvider
{
    DateTimeOffset now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => now;
    internal void Advance(TimeSpan span) => now += span;
}
