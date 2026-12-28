namespace Nrtk;

static class FieldTrialChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var ready = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var copy = ready.Builds.First(b => b.Origin != null) with { Id = "Личная проба", Version = 7 };
        var remote = ready.Builds.Single(b => b.Id == "Выносные узлы");
        var spare = remote with { Version = 2, RemoteNodes = remote.RemoteNodes! with { Selected = null } };
        ready = ready.Publish(copy).Publish(spare);
        foreach (var build in ready.Builds)
        foreach (var side in pass.Goals.Select(g => g.Side))
        {
            var plan = FieldTrial.Prepare(pass, ready, build, side).Plan.ExplicitControl();
            var catalog = ready.ForScenario(plan);
            using var episode = Episode.Load(Scenario.Write(catalog), Scenario.Write(plan));
            var selected = episode.Scenario.Vehicles[0];
            var lead = plan.Actors[0];
            Check.That(selected.Side == side && selected.BuildId == build.Id && selected.Version == build.Version &&
                ReferenceEquals(catalog.Builds[0], build) && plan.Vehicles.Skip(1).SequenceEqual(pass.Vehicles) &&
                episode.View(lead.Actor).Objective?.Vehicles is [var scorer] && scorer == lead.Vehicle &&
                episode.View(FieldTrial.Support).Self?.Vehicle == FieldTrial.Vehicle,
                $"Exact helper and scoring player's view · {build.Id} · {side}");
            if (side != pass.Goals[0].Side) continue;
            switch (build.Origin?.SourceId ?? build.Id)
            {
                case "Выносные узлы" when build.RemoteNodes?.Selected == null:
                    Check.That(!plan.Links.Any(l => l.From == FieldTrial.Vehicle), "Do not connect a wired bus directly to the air.");
                    break;
                case "Ретранслятор" or "Выносные узлы" or "air-pchelka-carrier":
                    episode.Advance(8);
                    Check.That(episode.Events.Any(e => e.Kind == "relay") && episode.View(lead.Actor).Self?.SampleUs > 0 &&
                        (build.Flight == null || episode.Machines[0].Flight?.Mode == AirMode.Hover),
                        "Deliver real telemetry through the selected bridge, including a flying carrier.");
                    break;
                case "sensor-ardronis-detect":
                    episode.Advance(25);
                    Check.That(episode.EventsFor(lead.Actor).Any(e => e.Live is
                        { Source: FieldTrial.Vehicle, Observations.Length: > 0 }), "Deliver sensor reports to the scoring pilot.");
                    break;
                case "sensor-pitbull-101":
                    episode.Advance(27);
                    Check.That(episode.Events.Any(e => e.Kind == "lost") && !plan.Actors[1].CanDrive &&
                        !plan.Actors[1].CanUsePayload, "A stationary jammer affects real deliveries without artificial commands.");
                    break;
                case "bobr":
                    episode.Advance(8);
                    Check.That(episode.Machines[0].Pose.Position.DistanceTo(selected.Start.Position) > 1 &&
                        build.Design.Parts.Any(p => p.Cargo), "Drive with the selected cargo.");
                    break;
                case "air-supercam-s350":
                    episode.Advance(8);
                    Check.That(episode.Machines[0].Flight?.Mode == AirMode.Wing, "Lift off from a real runway.");
                    break;
                case "mrcv" when build.Appearance?.Kit == KitKind.Engineer:
                    episode.Advance(34);
                    Check.That(episode.Events.Any(e => e.Kind == "work.done" && e.Source == FieldTrial.Vehicle) &&
                        episode.Fields.ActiveSites.Count == 0, "Clear the allied approach with the mounted tool.");
                    break;
            }
        }
        try { FieldTrial.Prepare(pass, ready, copy, pass.Goals[0].Side); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("A draft with identical name and revision must not enter a trial.");
    }
}
