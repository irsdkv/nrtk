using System.Net;
using System.Web;

namespace Nrtk;

// Ephemeral loopback sockets only. OAuth HTTP and signed identities remain synthetic.
static class PlanLoopbackChecks
{
    public static void Run() => RunAsync().GetAwaiter().GetResult();
    static async Task RunAsync()
    {
        using var f = new PlanAuthFixture();
        using var local = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task? browser = null;
        var account = await f.Auth.SignIn(null, (authorization, token) =>
        {
            var q = HttpUtility.ParseQueryString(authorization.Query);
            f.Nonce = q["nonce"]!;
            var redirect = new Uri(q["redirect_uri"]!);
            Check.That(redirect.Host == "127.0.0.1" && redirect.AbsolutePath == "/auth/callback" && q["prompt"] == "consent",
                "Native sign-in binds an exact loopback callback before opening the system browser.");
            browser = Task.Run(async () =>
            {
                using var wrongPath = await local.GetAsync(new Uri(redirect.GetLeftPart(UriPartial.Authority) + "/wrong?state=" + q["state"]), token);
                Check.That(wrongPath.StatusCode == HttpStatusCode.BadRequest, "Wrong callback path is refused.");
                using var wrongState = await local.GetAsync(new Uri(redirect + "?state=wrong&code=fake&client_id=oaiapp_a"), token);
                Check.That(wrongState.StatusCode == HttpStatusCode.BadRequest, "Unrelated callback cannot complete a pending sign-in.");
                using var valid = await local.GetAsync(new Uri(redirect + "?state=" + q["state"] + "&code=fake&client_id=oaiapp_a"), token);
                Check.That(valid.StatusCode == HttpStatusCode.OK, "Valid native callback completes once.");
            }, token);
            return Task.CompletedTask;
        }, true, limit.Token);
        await browser!;
        Check.That(account.PlanEnabled && f.TokenCalls == 1, "The actual callback reaches synthetic code exchange and signature validation.");
        using var cancel = new CancellationTokenSource();
        await PlanAuthChecks.Reject(() => f.Auth.SignIn(null, (_, _) => { cancel.Cancel(); return Task.CompletedTask; }, false, cancel.Token));
        Check.That((await f.Auth.Accounts()).Single().Registration == account.Registration && (await f.Auth.Accounts()).Single().Active,
            "Cancelling another native attempt preserves the validated active account.");
    }
}
