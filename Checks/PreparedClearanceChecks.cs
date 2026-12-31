namespace Nrtk;

static class PreparedClearanceChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var roster = PreparedEndurance.DefaultDefenders(catalog);
        var normal = PreparedEndurance.Create(pass, catalog, "Юг");
        var widest = PreparedEndurance.DefenseOptions(catalog).MaxBy(b => b.Drive.RadiusM)!;
        var full = PreparedEndurance.Create(pass, catalog, "Юг",
            Enumerable.Repeat(widest, PreparedEndurance.MaxDefenders).ToArray());
        foreach (var plan in new[] { normal, full })
        {
            Check.That(plan.Sites is [{ Kind: SiteKind.Rubble, Hazard: null }],
                "Only one finite, ordinary removable rubble site is added to the prepared economy battle.");
            var body = plan.Sites[0].Body;
            Check.That(plan.Goals.All(g => body.Center.DistanceTo(g.Center) > g.RadiusM + body.Radius + 4),
                "The optional site stays outside the public objective and cannot obstruct holding inside it.");
            foreach (var actor in plan.Actors)
            {
                var placement = plan.Vehicles.Single(v => v.Vehicle == actor.Vehicle);
                var build = catalog.Builds.Single(b => b.Id == placement.BuildId && b.Version == placement.Version);
                if (build.Flight != null) continue;
                double footprint = build.Design.Parts.Where(p => build.Design.OnBoard(p.Id)).Max(p =>
                {
                    var at = build.Design.PoseOf(p.Id);
                    return double.Hypot(at.X, at.Y) + double.Hypot(p.Profile.LengthM, p.Profile.WidthM) / 2;
                });
                Point before = placement.Start.Position;
                var points = actor.Charter.Split(';', StringSplitOptions.TrimEntries)
                    .Where(p => p.StartsWith("Через точку ", StringComparison.Ordinal))
                    .Select(p => p[12..].Split(' ')).Select(p => new Point(
                        double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture),
                        double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture)))
                    .Append(actor.Destination);
                if (plan.Goals.Single(g => g.Side == actor.Side).Vehicles?.Contains(actor.Vehicle) == true)
                    points = points.Append(plan.Goals.Single(g => g.Side == actor.Side).Center);
                foreach (var point in points)
                {
                    Check.That(Distance(body.Center, before, point) > body.Radius + footprint,
                        "Fitted ground bodies keep clear ordinary starts, approach segments, circle entries and reserve receiving routes.");
                    before = point;
                }
            }
        }
        Check.That(Prices.Quote(normal, catalog, "Юг").Total == 4316,
            "Public environmental composition does not change the finite paid default quote.");

        var engineer = catalog.Builds.First(b => b.Origin?.Name == "Пласт Поле" && b.Version == 1);
        var purchase = PreparedEndurance.Create(pass, catalog, "Юг", [.. roster[..^1], engineer]);
        var actorName = purchase.Actors.Single(a => a.Vehicle == "Оборона 10").Actor;
        Check.That(Prices.Quote(purchase, catalog, "Юг").Total == 4371 &&
            purchase.Actors.Single(a => a.Actor == actorName).InitialInfo.Contains("Работай X Y 0"),
            "A real selected clearance machine is affordable and receives the public ground-level instruction.");
        using var run = Episode.Load(Scenario.Write(catalog.ForScenario(purchase)), Scenario.Write(purchase));
        run.SetDirective(actorName, new("К точке 1710.5 1110"));
        Observation? report = null;
        for (int i = 0; i < 60; i++)
        {
            Second(run);
            var view = run.View(actorName);
            if (view.Self?.Pose.Position.DistanceTo(new(1710.5, 1110)) >= 1.5) continue;
            report = view.Observations.LastOrDefault(o => o.Environmental && o.Type == "Завал" && o.Area != null);
            if (report != null) break;
        }
        Check.That(report?.Area != null && run.NowUs - report.SampleUs < 2_000_000 &&
            run.View(actorName).Self is { AltitudeM: 0, Charges: 9 },
            "The player obtains a fresh classified environmental estimate and own ground navigation before ordering work.");
        var mark = report!.Area!;
        run.SetDirective(actorName, new(FormattableString.Invariant($"Работай {mark.Estimate.X:R} {mark.Estimate.Y:R} 0")));
        for (int i = 0; i < 35 && !run.Events.Any(e => e.Kind == "work.done"); i++) Second(run);
        Check.That(run.Fields.ActiveSites.Count == 0 && run.Machines.Single(m => m.Vehicle == "Оборона 10").Charges == 8 &&
            run.Events.Count(e => e.Kind == "work.done") == 1 &&
            run.EventsFor(actorName).Count(e => e.Request?.Function == FunctionKind.Payload) == 1,
            "One ordinary work instruction based on delivered coordinates completes exactly once and spends one purchased charge.");
    }

    private static void Second(Episode run)
    {
        for (int i = 0; i < 30; i++) run.Advance(1d / 30);
    }

    private static double Distance(Point p, Point a, Point b)
    {
        double x = b.X - a.X, y = b.Y - a.Y, length = x * x + y * y;
        double t = length == 0 ? 0 : Math.Clamp(((p.X - a.X) * x + (p.Y - a.Y) * y) / length, 0, 1);
        return p.DistanceTo(new(a.X + t * x, a.Y + t * y));
    }
}
