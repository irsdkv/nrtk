namespace Nrtk;

static class NetworkSetupChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name + ".json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog"));
        foreach (string preset in new[] { "pass", "mixed", "command", "communications", "campaign", "service" })
        {
            var plan = Scenario.Read<Scenario>(Read(preset)).ExplicitControl();
            var edited = plan.ExplicitNetwork(catalog.Builds);
            if (plan.Terminals.Length != 0)
            {
                Check.That(ReferenceEquals(edited, plan), $"Do not replace an explicit network · {preset}");
                continue;
            }
            var json = Scenario.Write(catalog.ForScenario(plan));
            using var source = Episode.Load(json, Scenario.Write(plan));
            using var saved = Episode.Load(json, Scenario.Write(edited));
            Check.That(plan.Terminals.Length == 0 && edited.Links.Length == 4 && edited.Resources.Length == 4 &&
                edited.Links.Select(l => l.Id).SequenceEqual(["канал 1", "канал 2", "канал 3", "канал 4"]) &&
                edited.Links.All(l => l.Resources.SequenceEqual([l.Id])) &&
                edited.Terminals.Count(t => t.Station != null) == 2,
                $"Freeze the original channel IDs, independent resources and both stations · {preset}");
            foreach (var a in plan.Actors.Where(a => !a.Local))
                Check.That(saved.Connection(a.Actor, a.Vehicle) && saved.Connection(a.Vehicle, a.Actor),
                    $"Keep both directions for {a.Actor}");
            source.Advance(2);
            saved.Advance(2);
            Check.That(source.Machines.SequenceEqual(saved.Machines) &&
                plan.Actors.All(a => source.View(a.Actor).Equals(saved.View(a.Actor))),
                $"The converted plan preserves the initial exchange · {preset}");
        }

        var pass = Scenario.Read<Scenario>(Read("pass"));
        var kit = catalog.Builds[0].StandaloneRelay(kit: true);
        var remote = pass with { Vehicles = [pass.Vehicles[0] with { BuildId = kit.Id, Version = kit.Version }, pass.Vehicles[1]] };
        var expanded = remote.ExplicitNetwork([kit, .. catalog.Builds]);
        var target = pass.Vehicles[0].Vehicle;
        foreach (var part in kit.RemoteNodes!.Parts)
        {
            string node = $"{target}/{part}";
            Check.That(expanded.Terminals.Any(t => t.Id == node && t.Relay) &&
                expanded.Links.Any(l => l.From == target && l.To == node && l.Line == part && l.LatencyUs == 0) &&
                expanded.Links.Any(l => l.From == node && l.To == target && l.Line == part) &&
                expanded.Links.Any(l => l.From == node && l.To == pass.Actors[0].Actor && l.Line == null),
                $"Keep cable directions and remote radio · {part}");
        }
    }
}
