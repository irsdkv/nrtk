using System.Text;
using System.Text.Json;

namespace Nrtk;

static class TerraPreparedRequestsChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var plan = TerraGame.Prepare(PreparedBattles.Grove(pass, catalog, null), catalog);
        var actor = plan.Actors.First(a => a.Program == TerraGame.Spec);
        using var run = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        string text = new('я', 20_000);
        ActorAction[] requests = [new() { Task = new(actor.Actor, "large", text) }, new() { Task = new(actor.Actor, "last", "Полный остаток") }];
        var context = new TerraToolContext(run, actor.Actor, run.View(actor.Actor), true, [], preparedRequests: requests);
        var tools = new TerraToolCatalog();
        JsonElement Call(object args)
        {
            var result = tools.Invoke(context, "prepared_requests", JsonSerializer.SerializeToElement(args));
            Check.That(JsonSerializer.SerializeToUtf8Bytes(result, TerraToolJson.Options).Length <= TerraToolJson.ResponseBytes,
                "Every prepared-request response respects the complete serialized-envelope budget.");
            return JsonSerializer.SerializeToElement(result, TerraToolJson.Options).GetProperty("result");
        }
        var first = Call(new { });
        Check.That(first.GetProperty("next").GetInt32() == 1 && first.GetProperty("items")[0].GetProperty("detail").ValueKind == JsonValueKind.Object,
            "An oversized request has an explicit detail reference and preserves continuation to the next request.");
        var recovered = new StringBuilder();
        int offset = 0;
        while (true)
        {
            var page = Call(new { index = 0, offset });
            recovered.Append(page.GetProperty("text").GetString());
            if (page.GetProperty("complete").GetBoolean()) break;
            int next = page.GetProperty("nextOffset").GetInt32();
            Check.That(next > offset, "A detail continuation must make progress.");
            offset = next;
        }
        var action = JsonSerializer.Deserialize<ActorAction>(recovered.ToString(), TerraToolJson.Options)!;
        var last = Call(new { after = 1 });
        Check.That(action.Task!.Text == text && last.GetProperty("complete").GetBoolean() &&
            last.GetProperty("items")[0].GetProperty("request").GetProperty("task").GetProperty("id").GetString() == "last" && run.NowUs == 0,
            "Read-only detail pages reconstruct exact Unicode data and expose the full remainder without executing requests.");
    }
}
