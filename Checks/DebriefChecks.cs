namespace Nrtk;

static class DebriefChecks
{
    public static void Run()
    {
        Outcome Yes(string side) => new(side, true, "Условия цели выполнены");
        Outcome No(string side) => new(side, false, "Причина не установлена");
        Check.That(DebriefText.Verdict([Yes("Север"), Yes("Юг")], false) == "Обе цели достигнуты" &&
            DebriefText.Verdict([No("Север"), No("Юг")], false) == "Ни одна цель не достигнута" &&
            DebriefText.Verdict([No("Север"), Yes("Юг")], false) == "Цель Синих достигнута",
            "Independent goals must not invent a winner or a draw from their separate assessments.");
        Check.That(DebriefText.Verdict([No("Север"), Yes("Юг")], true) == "Победа Синих" &&
            DebriefText.Verdict([No("Юг")], true) == "Поражение" &&
            DebriefText.Verdict([Yes("Юг")], true) == "Победа" &&
            DebriefText.Verdict([No("Юг")], false) == "Цель не достигнута",
            "A public one-side result and a research winner must keep their actual rule and side.");
        var missing = new GoalEvidence("Атлас", null, null, null, null, null, null, "Телеметрия не получена");
        var other = new GoalEvidence("Дубль", 9, 10, false, true, 1, null, "Вне зоны");
        var own = new GoalEvidence("Атлас", 5, 6, true, false, 0, "Заряды закончились", "В зоне · Заряды закончились");
        var report = new ActorReport("Альфа", No("Север"), null, [missing, other, own], []);
        Check.That(DebriefText.Observation(report, "Атлас") == own &&
            DebriefText.Observation(report with { Evidence = [missing] }, "Атлас") == null &&
            DebriefText.Observation(report with { Evidence = [own with { ReceivedUs = null }] }, "Атлас") == null,
            "The debrief selects a delivered observation and rejects missing or undelivered readings.");
        var attack = new GoalBrief("Север", default, 80, FunctionKind.Drive, ["Атлас"], true)
            { Contest = new(BattleKind.Position, true, 90, new(0)) };
        var defense = attack with { Side = "Юг", Contest = attack.Contest! with { Attacking = false } };
        string failedCapture = DebriefText.Referee(No("Север"), attack, ["Север", "Юг"]);
        Check.That(failedCapture.Contains("Синие удержали позицию") && failedCapture.Contains("90 с подряд") &&
            DebriefText.Referee(Yes("Юг"), defense, ["Север", "Юг"]) == failedCapture &&
            DebriefText.Referee(Yes("Север"), attack, ["Север", "Юг"]).Contains("Красные захватили позицию") &&
            DebriefText.Referee(No("Север"), null, ["Север", "Юг"]) == "Причина не установлена",
            "The same public position outcome must name the actual roles from either side without explaining an unknown objective.");
        Check.That(DebriefText.HistoricalReading(own with { Available = true, Problem = null }, FunctionKind.Drive)
                .Contains("Привод: работал") &&
            DebriefText.HistoricalReading(own with { Problem = null }, FunctionKind.Drive).Contains("Привод: не работал") &&
            DebriefText.HistoricalReading(own, FunctionKind.Payload).Contains("Нагрузка: Заряды закончились") &&
            DebriefText.HistoricalReading(own, FunctionKind.Payload).Contains("зарядов 0"),
            "A dated finding names the observed function and keeps actual payload/charge evidence.");
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var comms = Scenario.Read<Scenario>(Read("communications.json"));
        comms.Actors[0] = comms.Actors[0] with
        {
            Role = ActorRole.Commander, Feeds = [new("Атлас", Telemetry: false, Live: false), new("Глаз")], Charter = "Жди"
        };
        comms.Goals[0] = comms.Goals[0] with { Vehicles = ["Атлас", "Глаз"] };
        Episode Commander(Feed[] feeds)
        {
            var actors = comms.Actors.ToArray();
            actors[0] = actors[0] with { Feeds = feeds };
            var run = Episode.Load(Read("catalog.json"), Scenario.Write(comms with
                { PlayerSide = "Север", DurationUs = 18_000_000, Actors = actors }));
            run.SetDirective("Альфа", new("Жди"));
            run.RunToEnd();
            return run;
        }
        using var peerOnly = Commander(comms.Actors[0].Feeds);
        var commander = peerOnly.View("Альфа");
        var peerReport = peerOnly.ActorResult("Альфа");
        var peerReading = DebriefText.Observation(peerReport, "Атлас")!;
        var peer = commander.Peers.Single();
        string namedReading = DebriefText.HistoricalReading(peerReading, peerReport.Objective!.Function,
            commander.Brief.Directive?.Author == TextAuthor.Player);
        Check.That(commander.Self == null && commander.Brief.Directive is { Text: "Жди", Author: TextAuthor.Player } &&
            peerReading.Vehicle == "Глаз" && peerReading.SampleUs == peer.State.SampleUs && peerReading.ReceivedUs == peer.ReceivedUs &&
            namedReading == "Глаз · Вне зоны · Нагрузка не установлена" &&
            !DebriefText.EmptyCaptureWeapon(peerReport.Objective, "Атлас", commander.Self, commander.SelfReceivedUs),
            "A commander's own directive must not remove a different sampled machine's identity or turn its reading into own capture evidence.");
        Console.WriteLine($"Debrief provenance: Альфа · указание {commander.Brief.Directive!.Text}; primary Атлас has no sample; {namedReading}; sample={peerReading.SampleUs}; received={peerReading.ReceivedUs}");
        using var ownReading = Commander([new("Атлас"), new("Глаз")]);
        var ownReport = ownReading.ActorResult("Альфа");
        var ownSample = DebriefText.Observation(ownReport, "Атлас")!;
        Check.That(ownReading.View("Альфа").Self != null && ownSample.Vehicle == "Атлас" &&
            DebriefText.HistoricalReading(ownSample, ownReport.Objective!.Function, true).StartsWith("Атлас · ") &&
            !DebriefText.HistoricalReading(ownSample, ownReport.Objective.Function).StartsWith("Атлас · "),
            "Ordinary own telemetry remains preferred, with its name in the directive card or its existing observation heading.");
        using var noReading = Commander([new("Атлас", Telemetry: false, Live: false), new("Глаз", Telemetry: false, Live: false)]);
        Check.That(noReading.View("Альфа").Brief.Directive is { Text: "Жди", Author: TextAuthor.Player } &&
            DebriefText.Observation(noReading.ActorResult("Альфа"), "Атлас") == null,
            "A genuine directive without delivered telemetry must keep the no-observation path, without inventing a sampled machine.");
        Check.That(DebriefText.HistoricalReading(peerReading with { Vehicle = "Передовая обзорная камера" },
                peerReport.Objective.Function, true).StartsWith("Передовая обзорная камера · "),
            "Longer vehicle names remain intact at the start of the wrapped reading, rather than being lost with the directive heading.");
        CaptureNotice[] attempt = [new(16_647_280, CaptureStage.Started), new(30_123_200, CaptureStage.Reset)];
        var won = DebriefText.CaptureStory([.. attempt, new(129_262_500, CaptureStage.Started),
            new(219_262_500, CaptureStage.Completed)])!;
        var lost = DebriefText.CaptureStory(attempt)!;
        Check.That(won.Contains("00:30 — отсчёт прерван") && won.Contains("02:09 → 03:39") &&
            won.Contains("позиция взята") && lost.Contains("После сброса завершённого захвата не было") &&
            !lost.Contains("позиция взята") && !lost.Contains("перестала прерывать"),
            "The real win and alternate timeout must tell different public stories, without inventing who caused either turn.");
        Check.That(DebriefText.CaptureStory([]) == null &&
            DebriefText.CaptureStory([attempt[1]])!.StartsWith("00:30 — отсчёт прерван") &&
            DebriefText.CaptureStory([new(219_262_500, CaptureStage.Completed)])!.StartsWith("03:39 — позиция взята") &&
            !DebriefText.CaptureStory([new(219_262_500, CaptureStage.Completed)])!.Contains("→") &&
            DebriefText.CaptureStory([new(129_262_500, CaptureStage.Started)])!.Contains("до конца боя не завершена", StringComparison.OrdinalIgnoreCase),
            "Retained notices keep their public meaning when a start is missing or capture is unfinished.");
        Check.That(DebriefText.Clock(219_262_500) == "03:39" &&
            DebriefText.Clock(72L * 3_600_000_000) == "72:00:00",
            "The overview uses readable clocks without fractions or a 24-hour wrap.");
        var personal = new ActorBrief(ActorRole.Operator, true, "", null, "",
            new("", TextAuthor.Scenario, 1, 0), new("К точке 320 320", null, TextAuthor.Player, 40_000_000), 1, []);
        Check.That(DebriefText.RepeatPersonalDirective(attack, personal, false) &&
            !DebriefText.RepeatPersonalDirective(attack, personal with { Directive = null }, false) &&
            !DebriefText.RepeatPersonalDirective(attack, personal, true) &&
            !DebriefText.RepeatPersonalDirective(attack with { Contest = attack.Contest! with { Kind = BattleKind.Flag } }, personal, false),
            "The personal-directive experiment and primary retry share one decision; other modes and defense composition keep preparation primary.");
        var sample = new Telemetry("Атлас", 1, 218_000_000, new(default, 0), 100, 0, true, true, false, null)
            { Ground = GroundOrder.Go };
        Check.That(DebriefText.EmptyCaptureWeapon(attack, "Атлас", sample, 218_325_000) &&
            !DebriefText.EmptyCaptureWeapon(attack with { Vehicles = [] }, "Атлас", sample, 218_325_000) &&
            !DebriefText.EmptyCaptureWeapon(attack with { Function = FunctionKind.Payload }, "Атлас", sample, 218_325_000) &&
            !DebriefText.EmptyCaptureWeapon(attack, "Атлас", sample with { Ground = null }, 218_325_000) &&
            !DebriefText.EmptyCaptureWeapon(attack, "Атлас", sample with { Drive = false }, 218_325_000) &&
            !DebriefText.EmptyCaptureWeapon(attack, "Атлас", sample, null),
            "The no-ammo explanation requires a delivered own scoring ground-platform reading and a working drive; it cannot infer actual land support.");
    }
}
