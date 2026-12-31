namespace Nrtk;

static class FlagMissionChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var seed = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var build = catalog.Builds.Single(b => b.Origin?.Name == "Самородок Лента");
        var home = new Point(44, 80);
        var site = new Point(80, 44);
        string route = ReferenceProgram.WaypointCharter([new(44, 44), new(64, 44)], [new(64, 44), new(44, 44)]);
        string backupRoute = ReferenceProgram.WaypointCharter([new(44, 44), new(64, 44)], [new(44, 44), new(44, 64)]);
        PreparedMachine Machine(string side, string actor, string car, Point start, Point sector,
            string charter, bool scoring = true, bool hold = false) => new(
                new ActorProfile(side, actor, car, sector, true, false, 5_000_000, true)
                {
                    Role = ActorRole.Onboard, Charter = charter,
                    ReceivePublicObjective = !scoring, Directive = hold ? new("Жди") : null
                }, build, new(start, -Math.PI / 2), scoring);
        var plan = PreparedTeams.Compose(seed with
        {
            Map = Terrain.City, DurationUs = 180_000_000, EndWhen = "Север", Contest = new(BattleKind.Flag),
            Goals = [new("Север", home, 8, FunctionKind.Drive), new("Юг", site, 8, FunctionKind.Drive)]
        },
        [
            Machine("Север", "Курьер", "Первый", home, site, "Доставляй флаг; " + route),
            Machine("Север", "Сменный", "Второй", new(44, 110), new(80, 48), "Доставляй флаг; " + backupRoute, hold: true),
            Machine("Север", "Прикрытие", "Эскорт", site, new(80, 80), "Сопровождай флаг", false, true),
            Machine("Юг", "Охрана", "Защита", new(139, 75), new(120, 80), "Перехватывай флаг", hold: true)
        ], "Прикрытие", "Охрана");
        using var run = Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(plan));
        run.Advance(3);
        Check.That(run.Contest?.Flag == FlagState.AtBase && run.View("Прикрытие").Objective is
            { Vehicles.IsEmpty: true, Contest: { Kind: BattleKind.Flag, Carrying: false } },
            "A non-scoring escort inside the flag circle knows the public mission but cannot pick up the flag.");
        run.SetDirective("Прикрытие", null);
        for (int i = 0; i < 50 && run.View("Курьер").Objective?.Contest?.Carrying != true && !run.Finished; i++)
            run.Advance(1);
        Check.That(run.View("Курьер").Objective?.Contest?.Carrying == true &&
            run.View("Прикрытие").Peers.All(p => !p.State.CarryingFlag),
            "Only a delivered own cue tells the courier to return; allied telemetry exposes no carrier hint.");
        run.SetDirective("Курьер", new("Выключи привод"));
        run.Advance(3);
        Check.That(run.Contest is { Flag: FlagState.Dropped, DroppedAt: not null },
            "Losing eligibility drops the real token at its public location under ordinary rules.");
        using var resumed = Episode.Resume(run.Snapshot());
        foreach (var game in new[] { run, resumed })
        {
            game.SetDirective("Сменный", null);
            game.RunToEnd();
        }
        Check.That(run.Results.Single(r => r.Side == "Север").Achieved,
            "Another eligible courier recovers and delivers the public drop: " + run.Contest?.Flag + " · " +
            string.Join("; ", run.Machines.Select(m => $"{m.Vehicle}:{m.Pose.Position} drive={m.Drive}")) + " · " +
            string.Join("; ", run.EventsFor("Сменный").Where(e => e.Request != null).TakeLast(12).Select(e =>
                $"{e.TimeUs / 1e6}:{e.Request!.Target} {e.Detail}")));
        Check.That(run.Snapshot() == resumed.Snapshot(), "The dropped-flag continuation is identical after save/load.");
        var returns = run.EventsFor("Сменный").Where(e => e.Request?.Function == FunctionKind.Drive &&
            e.Input?.Objective?.Contest?.Carrying == true).Select(e => e.Request!.Target).ToArray();
        Check.That(returns.Contains(new(44, 44)) && returns.Contains(new(44, 64)) && returns.Contains(home) &&
            run.View("Прикрытие").Peers.All(p => !p.State.CarryingFlag) &&
            run.ActorResult("Прикрытие").Evidence.Length == 0,
            "Real return commands use the delivered cue and declared waypoints without granting escort eligibility or private carrier data.");
        Check.That(ReferenceProgram.Preview("Доставляй флаг; Сопровождай флаг; Перехватывай флаг")
            .All(p => p.Syntax == ReferenceSyntax.Command), "Flag duties are explicit editable program phrases.");
    }
}
