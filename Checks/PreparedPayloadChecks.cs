namespace Nrtk;

static class PreparedPayloadChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var roster = PreparedEndurance.DefaultDefenders(catalog);
        Build Pick(string name) => catalog.Builds.First(b => b.Origin?.Name == name && b.Version == 1);
        Scenario Purchase(Build build) => PreparedEndurance.Create(pass, catalog, "Юг", [build, .. roster.Skip(1)]);
        foreach (string name in new[] { "Пласт Поле", "Пласт Ключ", "Россыпь Отвал", "Базальт Каток" })
        {
            var plan = Purchase(Pick(name));
            var actor = plan.Actors[0];
            Check.That(actor.CanUsePayload && actor.Charter.Contains("Без воздействия") &&
                plan.Functions.Single(f => f.Vehicle == actor.Vehicle && f.Function == FunctionKind.Payload).Actor == actor.Actor &&
                plan.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(actor.Actor,
                    PermissionKind.Candidate, actor.Vehicle, FunctionKind.Payload)) &&
                Prices.Quote(plan, catalog, "Юг").Affordable,
                "A purchased installed clearance tool has ordinary assigned control, without automatic use or extra purchase cost.");
        }

        var engineer = Purchase(Pick("Пласт Поле"));
        var lead = engineer.Actors[0];
        using (var quiet = Episode.Load(Scenario.Write(catalog.ForScenario(engineer)), Scenario.Write(engineer)))
        {
            quiet.Advance(6);
            Check.That(!quiet.EventsFor(lead.Actor).Any(e => e.Request?.Function == FunctionKind.Payload) &&
                quiet.Machines.Single(m => m.Vehicle == lead.Vehicle).Charges == 9,
                "The contested-position lead does not spend a utility charge without an explicit instruction.");
        }

        // A small authored work fixture exercises normal installed tool control.
        // It does not assert that the unmodified map has any removable scenery.
        var start = engineer.Vehicles[0].Start.Position;
        var at = new Point(start.X - 4, start.Y);
        var terrain = new Terrain(engineer.Map);
        var site = new FieldSite("Проверка явной работы", SiteKind.Rubble, new(at, .75, 1));
        var fixture = engineer with { Sites = [site] };
        using var work = Episode.Load(Scenario.Write(catalog.ForScenario(fixture)), Scenario.Write(fixture));
        work.SetDirective(lead.Actor, new($"Работай {at.X} {at.Y} {terrain.HeightAt(at) + .5}"));
        work.Advance(40);
        Check.That(work.EventsFor(lead.Actor).Count(e => e.Request?.Function == FunctionKind.Payload) == 1 &&
            work.Events.Any(e => e.Kind == "work.done" && e.Source == lead.Vehicle) &&
            work.Fields.ActiveSites.Count == 0 && work.Machines.Single(m => m.Vehicle == lead.Vehicle).Charges == 8,
            "One explicit work order clears an accessible authored site using exactly one real charge.");

        var normal = PreparedEndurance.Create(pass, catalog, "Юг");
        var armed = normal.Actors[0];
        Check.That(armed.CanUsePayload && armed.Charter == "Оспаривай позицию" &&
            normal.Functions.Single(f => f.Vehicle == armed.Vehicle && f.Function == FunctionKind.Payload).Actor == armed.Actor &&
            Prices.Quote(normal, catalog, "Юг").Total == 4316,
            "Ordinary armed authority, combat duty and complete default cost remain intact.");
        var scout = normal.Vehicles.Single(v => v.Vehicle == "Оборона 09");
        var swap = PlacementAssessment.Inspect(normal, scout, roster[2], catalog.Builds).Result!;
        Check.That(ReferenceEquals(normal.Functions, swap.Functions) && ReferenceEquals(normal.Permissions, swap.Permissions) &&
            swap.Functions.Single(f => f.Vehicle == scout.Vehicle && f.Function == FunctionKind.Payload).Actor == null,
            "A later authored assembly swap does not silently grant new payload control.");
    }
}
