namespace Nrtk;

static class PreparedReportChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var roster = PreparedEndurance.DefaultDefenders(catalog);
        var engineer = catalog.Builds.First(b => b.Origin?.Name == "Пласт Поле" && b.Version == 1);
        foreach (var plan in new[] { PreparedEndurance.Create(pass, catalog, "Юг"),
            PreparedEndurance.Create(pass, catalog, "Юг", [engineer, .. roster.Skip(1)]) })
        {
            var leads = plan.Actors.Where(a => a.Superior == null).ToArray();
            Check.That(leads.Length == 2 && leads.All(a => !a.Charter.Contains("Доложи " + a.Actor)) &&
                plan.Actors.Where(a => a.Charter.Contains("Доложи ")).All(a =>
                    a.Addresses.Any(m => m.Address == a.Superior && m.CanSend)),
                "Generated leads do not address reports to themselves; ordinary scouts keep valid superior addresses.");
            using var run = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
            run.Advance(6);
            Check.That(leads.All(a => run.EventsFor(a.Actor).Any(e => e.Input?.Self != null) &&
                !run.EventsFor(a.Actor).Any(e => e.Decision?.Reply?.Reason.Contains("Недоступен адрес доклада") == true)),
                "Natural startup decisions use real telemetry without the generated self-address failure.");
        }
    }
}
