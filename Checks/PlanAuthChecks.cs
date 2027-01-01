using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.IdentityModel.Tokens;

namespace Nrtk;

// Synthetic HTTP and signed identities only: no sockets or external requests.
static class PlanAuthChecks
{
    public static void Run() => RunAsync().GetAwaiter().GetResult();
    static async Task RunAsync()
    {
        using var f = new PlanAuthFixture();
        var p = await f.Auth.Prepare(null, PlanAuthFixture.Redirect, false, default);
        var q = HttpUtility.ParseQueryString(p.Authorization.Query);
        Check.That(q["client_id"] == "dynamic_agent_client" && q["agent_name_hint"] == "nrtk" &&
            q["scope"] == PlanOAuth.Scopes && q["code_challenge"] == Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(p.Verifier))),
            "NRTK native registration requests the full grant with PKCE.");
        await Reject(() => f.Auth.Complete(p, new(PlanAuthFixture.Redirect + "?state=wrong&code=fake&client_id=oaiapp_a"), default));
        Check.That(f.TokenCalls == 0, "Wrong state cannot exchange a code.");
        f.Nonce = p.Nonce;
        var first = await f.Auth.Complete(p, f.Callback(p, "oaiapp_a"), default);
        await Reject(() => f.Auth.Complete(p, f.Callback(p, "oaiapp_a"), default));
        Check.That(first.Connected && first.PlanEnabled && first.Active && f.TokenCalls == 1 &&
            f.LastForm!["redirect_uri"] == PlanAuthFixture.Redirect.AbsoluteUri && f.LastForm["code_verifier"] == p.Verifier &&
            f.LastForm["client_id"] == "oaiapp_a", "Code exchange binds issued client, exact URI and verifier once.");
        foreach (string fault in new[] { "nonce", "issuer", "audience", "expired", "signature", "algorithm", "subject" })
        {
            var retry = await f.Auth.Prepare(first.Registration, PlanAuthFixture.Redirect, false, default);
            f.Nonce = retry.Nonce; f.Fault = fault;
            await Reject(() => f.Auth.Complete(retry, f.Callback(retry, "oaiapp_a"), default));
            Check.That((await f.Auth.Accounts()).Single().Active, "Rejected identity preserves the active account.");
        }
        f.Fault = null;
        var returning = await f.Auth.Prepare(first.Registration, PlanAuthFixture.Redirect, false, default);
        var rq = HttpUtility.ParseQueryString(returning.Authorization.Query);
        Check.That(returning.Host == p.Host && rq["client_id"] == "oaiapp_a" && rq["agent_name_hint"] is null &&
            rq["id_token_hint"] is null && returning.State != p.State, "Return preserves client/host without tokens in browser arguments.");
        await Reject(() => f.Auth.Complete(returning, f.Callback(returning, "oaiapp_other"), default));
        var denial = await f.Auth.Prepare(null, PlanAuthFixture.Redirect, false, default);
        int calls = f.TokenCalls;
        await Reject(() => f.Auth.Complete(denial, new(PlanAuthFixture.Redirect + "?state=" + denial.State + "&error=access_denied"), default));
        Check.That(f.TokenCalls == calls && (await f.Auth.Accounts()).Count == 1, "Declined consent cannot exchange or alter accounts.");
        using (var cancel = new CancellationTokenSource())
        { cancel.Cancel(); await Reject(() => f.Auth.Prepare(null, PlanAuthFixture.Redirect, false, cancel.Token)); }
        var bound = f.Auth.Bind(first.Registration);
        f.Subject = "synthetic-second";
        var second = await f.SignIn("oaiapp_b", "openid profile email");
        Check.That(second.Connected && !second.PlanEnabled, "Valid identity without plan scope remains signed in with usage disabled.");
        await Reject(() => f.Auth.Bind(second.Registration).Access());
        Check.That((await bound.Access()).ClientId == "oaiapp_a", "Account selection cannot change a game's billing registration.");
        f.Clock.Advance(TimeSpan.FromHours(1));
        var accesses = await Task.WhenAll(bound.Access(), f.NewAuth().Bind(first.Registration).Access());
        Check.That(f.RefreshCalls == 1 && accesses.All(a => a.Token == "synthetic-rotated-access") &&
            f.LastForm!["client_id"] == "oaiapp_a" && f.LastForm["scope"] is null, "Contending managers serialize refresh and retain omitted scopes.");
        Check.That(JsonSerializer.Serialize(accesses[0]) == "{}" && !accesses[0].ToString().Contains(accesses[0].Token), "Token handles cannot serialize or print credentials.");
        f.Clock.Advance(TimeSpan.FromHours(1)); f.Mode = "temporary";
        await Reject(() => bound.Access());
        Check.That((await f.Auth.Accounts()).Single(a => a.Registration == first.Registration).Connected, "Temporary refresh retains credentials.");
        f.Mode = "invalid_grant";
        await Reject(() => bound.Access());
        Check.That(!(await f.Auth.Accounts()).Single(a => a.Registration == first.Registration).Connected, "Terminal refresh clears unusable tokens only.");
        f.Mode = "initial";
        var reauth = await f.Auth.Prepare(second.Registration, PlanAuthFixture.Redirect, true, default);
        f.Nonce = reauth.Nonce;
        await f.Auth.Complete(reauth, f.Callback(reauth, "oaiapp_b"), default);
        f.RevokeFailures = 1;
        var signout = await f.Auth.SignOut(second.Registration);
        var after = await f.NewAuth().Prepare(second.Registration, PlanAuthFixture.Redirect, false, default);
        Check.That(signout.RemoteRevocationConfirmed && f.RevokeCalls == 2 && after.ClientId == "oaiapp_b" && after.Host == p.Host &&
            !(await f.Auth.Accounts()).Single(a => a.Registration == second.Registration).Connected, "Revocation retries network errors; sign-out preserves mapping and host without tokens.");
        var again = await f.Auth.Prepare(second.Registration, PlanAuthFixture.Redirect, false, default);
        f.Nonce = again.Nonce;
        await f.Auth.Complete(again, f.Callback(again, "oaiapp_b"), default);
        f.RevokeFailures = 3;
        var unavailable = await f.Auth.SignOut(second.Registration);
        Check.That(!unavailable.RemoteRevocationConfirmed && !(await f.Auth.Accounts()).Single(a => a.Registration == second.Registration).Connected,
            "Unavailable revocation still clears tokens locally and reports that remote revocation is unconfirmed.");
        var malformedAttempt = await f.Auth.Prepare(second.Registration, PlanAuthFixture.Redirect, false, default);
        f.Nonce = malformedAttempt.Nonce;
        await f.Auth.Complete(malformedAttempt, f.Callback(malformedAttempt, "oaiapp_b"), default);
        f.MalformedMetadata = true;
        var malformed = await f.Auth.SignOut(second.Registration);
        Check.That(!malformed.RemoteRevocationConfirmed && !(await f.Auth.Accounts()).Single(a => a.Registration == second.Registration).Connected,
            "Malformed discovery metadata preserves the explicit local-signout and remote-unconfirmed result.");
        if (!OperatingSystem.IsWindows())
            Check.That(File.GetUnixFileMode(f.Directory) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute) &&
                File.GetUnixFileMode(Path.Combine(f.Directory, "sessions.json")) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "Credentials are owner-only.");
    }
    internal static async Task Reject(Func<Task> action)
    {
        bool rejected = false;
        try { await action(); } catch (Exception ex) when (ex is InvalidOperationException or PlanAuthException or OperationCanceledException) { rejected = true; }
        Check.That(rejected, "Invalid/cancelled authorization must be rejected.");
    }
}
