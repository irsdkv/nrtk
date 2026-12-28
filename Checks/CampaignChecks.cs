namespace Nrtk;

static class CampaignChecks
{
    public static void Run()
    {
        const long second = 1_000_000, hour = 3600 * second;
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file + ".json"));
        string catalog = Read("catalog");
        var plan = Scenario.Read<Scenario>(Read("campaign"));
        var builds = Scenario.Read<Catalog>(catalog);
        Check.That(plan.DurationUs == 72 * hour && plan.IntervalUs == second &&
            plan.EndWhen == null && plan.Mode == DecisionMode.Comparison,
            "The three-day comparison must not stop on the opening move.");

        using var opening = Episode.Load(catalog, Scenario.Write(plan));
        opening.Advance(38);
        string[] sides = ["С", "Ю"];
        var startResult = opening.ResearchResults();
        var refused = opening.Events.Where(e => e.Kind == "control-refused").Select(e => e.Source).ToHashSet();
        foreach (string side in sides)
        {
            string id = $"Вездеход {side}";
            var start = plan.Vehicles.Single(v => v.Vehicle == id);
            var build = builds.Get(start.BuildId, start.Version);
            var unit = startResult.Equipment.Single(v => v.Vehicle == id);
            // A busy operator can refuse a handover. The incumbent must retain control in that case.
            var expected = refused.Contains(id) ? new ControlGrant(1, true, $"Борт {side}")
                : new ControlGrant(2, true, $"Водитель {side}");
            Check.That(unit.Control.Payload == expected &&
                opening.Machines.Single(v => v.Vehicle == id).Pose.Position != start.Start.Position,
                "The standing route must work independently of the outcome of the payload handover.");

            var aircraft = opening.Machines.Single(v => v.Vehicle == $"Стриж {side}");
            var goal = plan.Goals.Single(g => g.Side == aircraft.Side);
            Check.That(aircraft.Flight is { Landed: true } && aircraft.Camera &&
                aircraft.Pose.Position.DistanceTo(goal.Center) <= goal.RadiusM &&
                opening.Events.Where(e => e.Source == aircraft.Vehicle && e.Kind is "touchdown" or "contact")
                    .Select(e => e.Kind).SequenceEqual(["touchdown"]),
                "The campaign aircraft must land once without a collision and provide a camera inside the goal area.");

            // A necessary lower bound. Actual travel and transmissions spend additional energy.
            decimal idleDay = (decimal)build.Drive.IdleWatts * 24 * hour;
            var deliveries = plan.Deliveries.Where(d => d.Order.Recipient == id).OrderBy(d => d.AtUs).ToArray();
            Check.That(unit.InitialEnergyUj > idleDay && deliveries.Select(d => d.AtUs).SequenceEqual([24 * hour, 48 * hour]) &&
                deliveries.All(d => plan.Stock.Single(i => i.Id == d.Order.Item).Spare?.EnergyUj > idleDay),
                "The primary and each replacement must cover a day of idle draw before travel costs.");

            string reserve = $"Дозор {side}";
            var route = plan.SupplyRoutes.Single(r => r.Recipient == reserve);
            var pack = plan.Stock.Single(i => i.Id == $"Питание дозора {side}");
            long arrival = plan.Deliveries.Single(d => d.Order.Item == pack.Id).AtUs + route.PreparationUs + route.TransportUs;
            var driver = plan.People.Single(p => p.Id == $"Водитель {side}");
            Check.That(arrival >= 60 * hour && arrival < plan.DurationUs &&
                pack.Spare!.EnergyUj > (decimal)build.Drive.IdleWatts * (plan.DurationUs - arrival) &&
                plan.Reports.Any(r => r.Recipient == driver.Id && r.AtUs > arrival && r.AtUs < plan.DurationUs &&
                    !driver.Rest.Any(rest => rest.StartUs <= r.AtUs && r.AtUs < rest.EndUs)),
                "After hour 60 the relief pack must reach the unit and a driver must be on duty for a new report.");
        }

        // Project the service sequence into one minute. Lose the first two cameras on both
        // sides so an inert spare or a landed aircraft cannot satisfy this check.
        var service = plan with
        {
            DurationUs = 65 * second,
            Vehicles = [.. plan.Vehicles.Select(v => v.Vehicle.StartsWith("Вездеход ") || v.Vehicle.StartsWith("Стриж ")
                ? v with { Conditions = [.. v.Conditions, new("camera", Durability: 0)] } : v)],
            Deliveries = [.. plan.Deliveries.Select(d => d with { AtUs = d.AtUs / hour * second / 2 })],
            SupplyRoutes = [.. plan.SupplyRoutes.Select(r => r with { PreparationUs = second, TransportUs = second })],
            WorkOrders = [.. plan.WorkOrders.Select(w => w with { DurationUs = second })]
        };
        using var trial = Episode.Load(catalog, Scenario.Write(service));
        trial.Advance(25);
        foreach (string side in sides)
            Check.That(trial.PartState($"Дозор {side}", "drive").Durability > 0 &&
                !trial.Machines.Single(m => m.Vehicle == $"Дозор {side}").Drive,
                "The repaired drive alone cannot power the relief vehicle.");
        trial.RunToEnd();
        var result = trial.ResearchResults();
        foreach (string side in sides)
        {
            Check.That(trial.PartState($"Вездеход {side}", "battery").Serial == $"Батарея {side}" &&
                trial.PartState($"Дозор {side}", "battery").Serial == $"Питание дозора {side}" &&
                result.Candidates.Any(c => c.Vehicle == $"Дозор {side}" && c.Achieved) &&
                trial.View($"Старший {side}").Peers.Any(p => p.State.Vehicle == $"Дозор {side}" &&
                    p.State.Camera && trial.NowUs - p.State.SampleUs < 8 * second),
                "Service must install the second primary pack and restore a mobile camera with delivered telemetry.");
        }
    }
}
