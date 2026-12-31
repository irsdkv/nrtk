namespace Nrtk;

static class MailSubmissionChecks
{
    private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));

    public static void Run()
    {
        var setup = Scenario.Read<Scenario>(Read("pass.json"));
        string friendly = setup.Actors[0].Actor, opponent = setup.Actors[1].Actor;
        setup = setup with
        {
            PlayerSide = setup.Actors[0].Side,
            Actors = setup.Actors.Select(a => a with
            {
                Addresses = [new(a.Actor == friendly ? opponent : friendly)],
                Directive = new("Жди задачи")
            }).ToArray()
        };
        using var original = Episode.Load(Read("catalog.json"), Scenario.Write(setup));
        using var detailed = Episode.Load(Read("catalog.json"), Scenario.Write(setup));
        var before = detailed.View(opponent).Brief;
        Check.That(detailed.SendPlayerMail(opponent, friendly, "Остановись") is { Accepted: false } &&
            detailed.View(opponent).Brief == before && !detailed.EventsFor(opponent).Any(e => e.Kind == "queued"),
            "Player mail cannot impersonate an opposing participant or rewrite its instruction.");
        long? legacy = original.SendMail(friendly, opponent, "Остановись", confirm: true);
        var result = detailed.SendPlayerMail(friendly, opponent, "Остановись", confirm: true);
        Check.That(result.Number == legacy && result.Accepted && !result.Partial &&
            original.Snapshot() == detailed.Snapshot() && detailed.View(opponent).Brief == before,
            "Detailed player admission preserves the existing transmission, timing and instructions.");
        Check.That(original.SendMail(opponent, friendly, "Исследовательский запрос") != null,
            "The existing manual API retains its researcher-facing capabilities.");
    }
}
