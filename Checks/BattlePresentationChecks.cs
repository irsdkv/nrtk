namespace Nrtk;

static class BattlePresentationChecks
{
    public static void Run()
    {
        Resolution();
        Reports();
        FirstMatch();
    }

    private static void Resolution()
    {
        var terrain = new Terrain();
        var design = AssemblyDesign.Standard();
        var root = design.Root;
        var point = new Point(40, 80);
        var pose = new Transform3(point.X, point.Y, terrain.HeightAt(point) + root.Profile.HeightM / 2);
        var profile = new EffectProfile(new("Применение", 100, 200, 1), new("Заряд", 1, 1), new(1, 0, 2));
        var payload = new Payload(profile, design);
        var target = new ImpactTarget("Цель", design, _ => pose, payload) { Parts = [root] };
        var command = new Command(1, "Актор", "Источник", FunctionKind.Payload, point, 0, 100);
        var effect = new PendingEffect(command, point, 100, profile);
        var reports = new List<EffectPresentation>();
        using var log = new Journal();
        effect.Resolve([target], terrain, new Random(1), log, present: reports.Add);
        Check.That(reports is [{ Kind: BattleActionKind.Impact, Target: "Цель", Part: not null, At: not null,
                Before: { } before, After: { } after }] && before.Durability > after.Durability && after.Durability > 0,
            "An actual hit supplies typed location, recipient and real damage without journal parsing.");
        reports.Clear();
        (effect with { Profile = profile with { Impact = new(0, 500, 2) } })
            .Resolve([target], terrain, new Random(1), log, present: reports.Add);
        Check.That(reports.Single() is { Before: { } a, After: { } b } &&
            a.Durability == b.Durability && b.Durability > 0 && b.OutageUntilUs > effect.DueUs,
            "A temporary outage stays distinct from damaged or destroyed structure.");
        reports.Clear();
        (effect with { Profile = profile with { Delivery = profile.Delivery with { HitChance = 0 } } })
            .Resolve([target], terrain, new Random(1), log, present: reports.Add);
        Check.That(reports is [{ Kind: BattleActionKind.Miss, Miss: EffectMiss.Spread, At: null, Target: null }],
            "A probabilistic miss does not invent an impact location or recipient.");
        reports.Clear();
        (effect with { Profile = profile with { Impact = new(10_000, 0, 2) } })
            .Resolve([target], terrain, new Random(1), log, present: reports.Add);
        Check.That(reports.Single().After is { Durability: 0, OutageUntilUs: 0 },
            "Permanent destruction is not represented as a recoverable outage.");
    }

    private static void Reports()
    {
        var before = new Telemetry("Своя", 1, 0, new(new(40, 80), 0), 10, 3, true, true, true, null)
        {
            Devices = [new("payload", FunctionKind.Payload, "Заряд", 3, 0, null)]
        };
        var after = before with
        {
            Sequence = 2, SampleUs = 1_000_000, Charges = 2,
            LastResult = new(1, true, "", 500_000, "payload", "Заряд"),
            Devices = [before.Devices[0] with { Charges = 2 }]
        };
        Check.That(BattlePresentation.ConfirmedRelease(before, after) is { TimeUs: 500_000, SampleUs: 1_000_000 } &&
            BattlePresentation.ConfirmedRelease(before, after with { Charges = 3, Devices = before.Devices }) == null &&
            BattlePresentation.ConfirmedRelease(before, after with { LastResult = after.LastResult with { Accepted = false } }) == null &&
            BattlePresentation.ConfirmedRelease(before, after with { NavigationAvailable = false }) == null,
            "Only new delivered acceptance plus actual spent ammo confirms a shot at an available reported source pose.");
        var boundary = after with { LastResult = after.LastResult with { AtUs = 0 } };
        Check.That(BattlePresentation.ConfirmedRelease(before, boundary) is { TimeUs: 0 } &&
            BattlePresentation.ConfirmedRelease(before, boundary with { Devices = before.Devices }) == null,
            "A newly observed acceptance at the before-sample instant needs actual same-device consumption, including time zero.");
        var seen = before with { LastResult = boundary.LastResult };
        Check.That(BattlePresentation.ConfirmedRelease(seen, boundary) == null &&
            BattlePresentation.ConfirmedRelease(seen, boundary with
                { LastResult = boundary.LastResult with { Reason = "Retained result", Part = "payload" } }) == null &&
            BattlePresentation.ConfirmedRelease(seen, boundary with
                { Sequence = 3, SampleUs = 2_000_000, Devices = [boundary.Devices[0] with { Charges = 1 }] }) == null,
            "An already accepted command is not a second shot when retained into another sample or followed by further stock changes.");
        var later = before with { SampleUs = 250_000 };
        Check.That(BattlePresentation.ConfirmedRelease(later, boundary) == null &&
            BattlePresentation.ConfirmedRelease(before, after with
                { LastResult = after.LastResult with { AtUs = after.SampleUs + 1 } }) == null,
            "Results outside the closed pair of sample times provide no release evidence.");
        foreach (var mode in new[] { DeliveryMode.Drop, DeliveryMode.SingleUse })
            Check.That(BattlePresentation.ConfirmedRelease(before, after with
            {
                Devices = [after.Devices[0] with { Use = new(mode, 100, 1, 2) }]
            }) == null && BattlePresentation.ConfirmedRelease(before, boundary with
            {
                Devices = [boundary.Devices[0] with { Use = new(mode, 100, 1, 2) }]
            }) == null, "Conditional preparation never masquerades as an actual release, including an equal-time acceptance.");
        Check.That(BattlePresentation.ConfirmedRelease(before, boundary with
            { Devices = [boundary.Devices[0] with { WorkReachM = 2 }] }) == null,
            "An equal-time engineering cycle is not a shot.");
    }

    private static void FirstMatch()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        using var run = Episode.Load(Read("catalog.json"), Read("pass.json"));
        var previous = new Dictionary<string, Telemetry>();
        var releases = new HashSet<long>();
        int confirmed = 0, impacts = 0;
        bool knownDamage = false;
        while (!run.Finished)
        {
            run.Advance(.1);
            foreach (var cue in run.ResearchActions)
            {
                if (cue.Kind == BattleActionKind.Release) releases.Add(cue.CommandId);
                if (cue.Kind == BattleActionKind.Impact) impacts++;
                if (cue.Effect is { Target: { } target, Part: { } part, Before: { } a, After: { } b } &&
                    b.Durability < a.Durability)
                    knownDamage |= run.ResearchCondition(target).Faults.Any(f => f.Part == part && f.Damaged);
            }
            foreach (var actor in run.Scenario.Actors)
            {
                var sample = run.View(actor.Actor).Self;
                if (sample == null || previous.TryGetValue(actor.Actor, out var old) && old.Sequence == sample.Sequence) continue;
                if (previous.TryGetValue(actor.Actor, out old) && BattlePresentation.ConfirmedRelease(old, sample) != null)
                    confirmed++;
                previous[actor.Actor] = sample;
            }
        }
        Console.WriteLine($"First match presentation: {releases.Count} actual releases, {confirmed} delivered shot confirmations, {impacts} visible impact frames.");
        Check.That(releases.Count > 0 && confirmed > 0 && impacts > 0,
            "The real first match has visible, substantiated player shots as well as researcher impacts.");
        Check.That(knownDamage, "A real battle's damaged node reaches the typed researcher condition projection.");
        using var saved = Episode.Resume(run.Snapshot());
        Check.That(saved.ResearchActions.Count == 0 && saved.Snapshot() == run.Snapshot(),
            "Transient presentation changes neither saves nor model history, and reopening does not replay old explosions.");
        using var player = Episode.Load(Read("catalog.json"), Scenario.Write(run.Scenario with { PlayerSide = run.Scenario.Actors[0].Side }));
        try { _ = player.ResearchActions; throw new Exception("Research actions leaked into a player session."); }
        catch (InvalidOperationException) { }
        try { _ = player.ResearchCondition(player.Scenario.Vehicles[0].Vehicle); throw new Exception("Exact health leaked into a player session."); }
        catch (InvalidOperationException) { }
    }
}
