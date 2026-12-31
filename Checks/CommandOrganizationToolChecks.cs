using System.Text.Json;

namespace Nrtk;

static class CommandOrganizationToolChecks
{
    static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
    static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value, TerraToolJson.Options);
    static bool Success(object value) => JsonSerializer.SerializeToElement(value, TerraToolJson.Options).GetProperty("ok").GetBoolean();

    sealed class Fixed(string actor, ActorAction[] actions) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) => new(new ProgramReply(
            call.Input.Actor == actor && call.Input.NowUs == 0 ? actions : [], "Fixed nomination", call.Memory));
    }

    public static void Run()
    {
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var plan = TerraGame.Prepare(PreparedBattles.Grove(pass, catalog, null), catalog);
        string commander = plan.Actors.Single(a => a.Side == "Север" && a.Role == ActorRole.Commander).Actor;
        Check.That(plan.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey("Вектор", PermissionKind.Candidate, "Атлас", FunctionKind.Drive)),
            "The real Grove preset retains its explicitly declared relief candidate; command conversion must not pin the incumbent.");
        using var source = Episode.Load(Scenario.Write(catalog), Scenario.Write(plan));
        using var preparation = new TerraPreparation(source);
        var tool = new TerraOrganizationTools();
        var input = Args(new { vehicle = "Атлас", function = "Drive", expectedNumber = 1, candidate = "Вектор" });
        var draftContext = new TerraToolContext(preparation.Episode, commander, preparation.Episode.View(commander), true, [], preparation);
        Check.That(Success(tool.Invoke(draftContext, "assign_control", input)) &&
            preparation.Episode.AssignmentsFor("Атлас").Drive is { Actor: "Вектор", Number: 1 } &&
            preparation.Episode.AssignmentsFor("Атлас").Payload.Actor == "Альфа",
            "The actual assign_control tool changes the qualified initial drive controller without changing payload control.");
        string before = Scenario.Write(preparation.Scenario);
        Check.That(!Success(tool.Invoke(new(preparation.Episode, commander, preparation.Episode.View(commander), true, [], preparation),
                "assign_control", Args(new { vehicle = "Атлас", function = "Drive", expectedNumber = 1, candidate = "Бета" }))) &&
            Scenario.Write(preparation.Scenario) == before,
            "An unauthorized initial candidate produces a correctable tool error and leaves the preparation draft intact.");

        using var battle = source.PreparedCommandOrganization(plan);
        List<ActorAction> staged = [];
        Check.That(Success(tool.Invoke(new(battle, commander, battle.View(commander), false, staged), "assign_control", input)) &&
            staged is [{ Handover.Candidate: "Вектор" }] && battle.AssignmentsFor("Атлас").Drive.Actor == "Альфа",
            "A battle tool call stages a handover and cannot bypass the network or grant function control immediately.");
        var fixedProgram = new Fixed(commander, [.. staged]);
        foreach (var actor in battle.Scenario.Actors.Where(a => TerraGame.IsTerra(a.Program))) battle.Bind(actor.Actor, fixedProgram);
        battle.Advance(4);
        Check.That(battle.AssignmentsFor("Атлас").Drive is { Actor: "Вектор", Number: 2 } &&
            battle.AssignmentsFor("Атлас").Payload.Actor == "Альфа" &&
            battle.Events.Any(e => e.Kind == "assignment" && e.Source == "Атлас" && e.TimeUs > 0),
            "The real prepared mode admits a qualified relief through the tool, delivery and normal assignment number; unrelated functions continue.");
    }
}
