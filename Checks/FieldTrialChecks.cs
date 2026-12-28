namespace Nrtk;

static class FieldTrialChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var ready = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var copy = ready.Builds.Single(b => b.Origin?.SourceId == "air-pchelka-carrier") with
            { Id = "Личная проба", Version = 7, Appearance = null };
        var remote = ready.Builds.Single(b => b.Id == "Выносные узлы");
        var spare = remote with { Version = 2, RemoteNodes = remote.RemoteNodes! with { Selected = null } };
        var weak = remote with { Version = 3,
            Assembly = remote.Assembly with { Battery = remote.Assembly.Battery with { OutputWatts = 1 } } };
        var radio = copy.Design.Owner(FunctionKind.Radio)!;
        var wire = copy.Design.Connections.Single(c => c.To == radio.Id && c.Service == Service.Power);
        var offline = copy with { Version = 8, Design = copy.Design.Cut(wire) };
        var jammer = ready.Builds.Single(b => b.Origin?.SourceId == "sensor-pitbull-101");
        var supply = jammer.Design.Connections.Single(c => c.Service == Service.Power &&
            jammer.Design.Get(c.To).Profile.Suppression != null);
        var silent = jammer with { Version = 2, Design = jammer.Design.Cut(supply) };
        ready = ready.Publish(copy).Publish(spare).Publish(offline).Publish(weak).Publish(silent);
        foreach (var build in ready.Builds)
        foreach (var side in pass.Goals.Select(g => g.Side))
        {
            var trial = FieldTrial.Prepare(pass, ready, build, side);
            var plan = trial.Plan.ExplicitControl();
            var catalog = ready.ForScenario(plan);
            using var episode = Episode.Load(Scenario.Write(catalog), Scenario.Write(plan));
            var selected = episode.Scenario.Vehicles[0];
            var lead = plan.Actors[0];
            var leadView = episode.View(lead.Actor);
            Check.That(selected.Side == side && selected.BuildId == build.Id && selected.Version == build.Version &&
                ReferenceEquals(catalog.Builds[0], build) && plan.Vehicles.Skip(1).SequenceEqual(pass.Vehicles) &&
                leadView.Objective?.Vehicles is [var scorer] && scorer == lead.Vehicle &&
                episode.View(FieldTrial.Support).Self?.Vehicle == FieldTrial.Vehicle,
                $"Exact helper and scoring player's view · {build.Id} · {side}");
            var support = episode.View(FieldTrial.Support);
            Check.That(support.Objective == null && support.Brief.InitialInfo == trial.Brief &&
                trial.Brief.Split('\n') is [{ Length: > 0 }, { Length: > 0 }] &&
                support.Brief.Directive == null && support.Brief.Tasks.IsEmpty &&
                leadView.Brief.InitialInfo == lead.InitialInfo && lead.InitialInfo != trial.Brief &&
                lead.InitialInfo.Split('\n') is [var role, { Length: > 0 }] &&
                role.Contains(FieldTrial.Vehicle) && role.Contains(FieldTrial.Support) &&
                !leadView.Controls.Any(c => c.Actor == lead.Actor && c.Vehicle == FieldTrial.Vehicle) &&
                plan.Actors[2].InitialInfo == pass.Actors.Single(a => a.Side != side).InitialInfo,
                "Personal trial notes must not expose the objective, create orders or inform the opponent.");
            if (side != pass.Goals[0].Side) continue;
            if (build.Effect.Delivery.Mode == DeliveryMode.Drop)
            {
                var option = build.PayloadOptions().Single();
                string order = $"Сбрось {option.Part} / {option.Effect.Load.Name}";
                var loads = build.DropParts(option).ToArray();
                var paid = Prices.Quote(build, selected);
                var empty = Prices.Quote(build, selected with { Charges = 0 });
                Check.That(trial.Brief.Contains(order) && loads.Length == option.Charges && paid.Total > empty.Total &&
                    paid.Lines.Where(l => l.Serial != null).SequenceEqual(empty.Lines.Where(l => l.Serial != null)) &&
                    episode.Inspect(FieldTrial.Vehicle).ArmedDrops.SequenceEqual(loads.Select(p => p.Id)),
                    $"{build.Id}: each charge has a paid physical item. Empty stock keeps the same hardware.");
                episode.Advance(30);
                Check.That(episode.Machines[0].Charges == option.Charges, $"{build.Id}: no automatic drop.");
                episode.SetDirective(FieldTrial.Support, new(order));
                episode.Advance(12);
                var releases = episode.Events.Where(e => e.Kind == "drop.release" && e.Source == FieldTrial.Vehicle).ToArray();
                Check.That(releases.Length == 1 && episode.Machines[0].Charges == option.Charges - 1 &&
                    !episode.Inspect(FieldTrial.Vehicle).Design.OnBoard(loads[0].Id) &&
                    episode.Events.Any(e => e.Source == FieldTrial.Vehicle && e.Kind is "effect.hit" or "effect.miss" &&
                        e.TimeUs > releases[0].TimeUs), $"{build.Id}: pay for exactly one release and resolve at contact. " +
                        string.Join(", ", episode.EventsFor(FieldTrial.Support).TakeLast(4).Select(e => e.Detail)));
            }
            if (build.Effect.Delivery.Mode == DeliveryMode.SingleUse)
            {
                var point = selected.Start.Position;
                string order = $"Примени payload / {build.Effect.Load.Name} / ";
                Check.That(trial.Brief.Contains(order), "Describe the actual single-use option.");
                episode.SetDirective(FieldTrial.Support, new($"{order}{point.X} {point.Y} 1"));
                episode.Advance(4);
                Check.That(episode.Inspect(FieldTrial.Vehicle).Damage.CarrierSpent && episode.Machines[0].Charges == 0,
                    $"{build.Id}: the trial operator can authorize one local application.");
            }
            switch (build.Origin?.SourceId ?? build.Id)
            {
                case "Выносные узлы" when build.RemoteNodes?.Selected == null:
                    Check.That(!plan.Links.Any(l => l.From == FieldTrial.Vehicle), "Do not connect a wired bus directly to the air.");
                    break;
                case "Выносные узлы" when build.Version == weak.Version:
                case "air-pchelka-carrier" when build.Id == offline.Id && build.Version == offline.Version:
                    episode.Advance(8);
                    string reason = build.RemoteNodes == null ? "Нет питания" : "Не хватает мощности передатчику";
                    Check.That(trial.Brief.Contains(reason) && trial.Brief.Contains("напрямую") &&
                        !lead.Feeds.Any(f => f.Source == FieldTrial.Vehicle) &&
                        !plan.Links.Any(l => l.From == FieldTrial.Vehicle || l.To == FieldTrial.Vehicle) &&
                        episode.View(lead.Actor).Self?.SampleUs > 0 &&
                        episode.Machines.Single(m => m.Vehicle == lead.Vehicle).Pose.Position !=
                            pass.Vehicles.Single(v => v.Vehicle == lead.Vehicle).Start.Position,
                        "An unpowered helper must not interrupt control of the scoring vehicle.");
                    break;
                case "Ретранслятор" or "Выносные узлы" or "air-pchelka-carrier":
                    episode.Advance(8);
                    Check.That(episode.Events.Any(e => e.Kind == "relay") && episode.View(lead.Actor).Self?.SampleUs > 0 &&
                        (build.Flight == null || episode.Machines[0].Flight?.Mode == AirMode.Hover),
                        "Deliver real telemetry through the selected bridge, including a flying carrier.");
                    break;
                case "sensor-ardronis-detect":
                    episode.Advance(25);
                    Check.That(trial.Brief.Contains(lead.Actor) && episode.EventsFor(lead.Actor).Any(e => e.Live is
                        { Source: FieldTrial.Vehicle, Observations.Length: > 0 }), "Deliver sensor reports to the named pilot.");
                    using (var resumed = Episode.Resume(episode.Snapshot()))
                    {
                        Check.That(resumed.View(FieldTrial.Support).Brief.InitialInfo == trial.Brief &&
                            resumed.View(lead.Actor).Brief.InitialInfo == lead.InitialInfo,
                            "Resume with both exact personal briefings.");
                    }
                    break;
                case "sensor-pitbull-101":
                    episode.Advance(27);
                    bool powered = build.Version == jammer.Version;
                    Check.That(episode.Events.Any(e => e.Kind == "lost") == powered &&
                        trial.Brief.Contains("без питания") != powered && lead.InitialInfo!.Contains("без питания") != powered &&
                        !plan.Actors[1].CanDrive && !plan.Actors[1].CanUsePayload,
                        "Both roles must see whether the stationary suppressor can affect deliveries at startup.");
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
                    var plain = plan with { Actors = [.. plan.Actors.Select(a => a with { InitialInfo = "" })] };
                    using (var control = Episode.Load(Scenario.Write(catalog), Scenario.Write(plain)))
                    {
                        control.Advance(34);
                        Check.That(episode.Events.Select(e => e.Decision).SequenceEqual(control.Events.Select(e => e.Decision)),
                            "The retry example must not change the decisions or issue another order.");
                    }
                    break;
            }
        }
        try { FieldTrial.Prepare(pass, ready, copy, pass.Goals[0].Side); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("A draft with identical name and revision must not enter a trial.");
    }
}
