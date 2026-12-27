namespace Nrtk;

static class OrganizationChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var first = scenario.Actors[0] with
        {
            Charter = "Жди", InitialInfo = "Обслуживание завершено",
            InitialTasks = [new("A", "Осмотреть"), new("B", "Доложить")], Directive = new("Один раз", "A")
        };
        scenario.Actors[0] = first;
        var episode = Episode.Load(Read("catalog.json"), Scenario.Write(scenario with { PlayerSide = first.Side }));
        var actor = first.Actor;
        var peer = scenario.Actors[1].Actor;
        var original = episode.View(actor);
        var other = episode.View(peer).Brief;
        episode.Advance(0.3);
        episode.Paused = true;
        long editedAt = episode.NowUs;
        try
        {
            episode.SetCharter(peer, "Жди");
            throw new Exception("The player's edits must not cross sides.");
        }
        catch (InvalidOperationException) { }
        episode.SetCharter(actor, "Действуй");
        episode.SetDirective(actor, new("Завершено"));
        Check.That(episode.View(actor).Brief.Directive is { TaskId: null, Text: "Завершено" },
            "An unbound instruction needs no task.");
        episode.SetDirective(actor, new("Батареи проверены", "B"));
        var changed = episode.View(actor).Brief;
        Check.That(original.Brief.Charter.Text == "Жди" && original.Brief.Directive?.TaskId == "A" &&
            episode.View(peer).Brief == other && changed.Charter is { Text: "Действуй", Revision: 2, Author: TextAuthor.Player } &&
            changed.Directive is { TaskId: "B", Text: "Батареи проверены" } &&
            changed.Tasks.All(t => t.State == TaskState.Active),
            "Mid-decision edits must preserve old inputs, peers and actual task states.");
        try
        {
            episode.SetDirective(actor, new("Недопустимо", "C"));
            throw new Exception("An unknown assignment cannot receive a directive.");
        }
        catch (ArgumentException) { }
        episode.Paused = false;
        episode.Advance(1.7);
        var resumed = Episode.Resume(episode.Snapshot());
        var inputs = resumed.EventsFor(actor).Where(e => e.Kind == "decision").Select(e => e.Input!.Brief).ToArray();
        Check.That(inputs.SequenceEqual([original.Brief, changed]) && resumed.View(actor).Brief == changed &&
            resumed.EventsFor(actor).Count(e => e.Kind == "intervention" && e.TimeUs == editedAt) == 3,
            "Restored history must distinguish the issued texts and all intervening edits.");
        resumed.SetDirective(actor, null);
        Check.That(Episode.Resume(resumed.Snapshot()).View(actor).Brief.Directive == null,
            "A withdrawn directive must stay withdrawn on resume.");
    }
}
