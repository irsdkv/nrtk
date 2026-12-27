namespace Nrtk;

static class PowerChecks
{
    public static void Run()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json");
        var build = Scenario.Read<Catalog>(File.ReadAllText(file)).Builds[0];
        var design = AssemblyDesign.Standard();
        var generator = design.Get("generator");
        var supply = new PowerProfile(OutputWatts: 200, FuelMl: .155m, JoulesPerMl: 1000, IdleWatts: 5);
        generator = generator with { Profile = generator.Profile with { Power = supply } };
        var converter = PartTemplates.Create(PartKind.Converter);
        converter = converter with
        {
            Power = new PowerProfile(OutputWatts: 100, EfficiencyPercent: 50),
            Ports = converter.Ports.Select(p => p.Id == "out" ? p with { Direction = PortDirection.Both } : p).ToArray()
        };
        var shared = design with
        {
            Parts = [.. design.Parts.Where(p => p.Id != generator.Id), generator,
                new("bus", converter, null, null, new(0, 3, .1))],
            Connections = [.. design.Connections.Select(c =>
                c.Service == Service.Power && c.To is "radio" or "drive" ? c with { From = "bus" } : c),
                new("generator", "out", "bus", "in", Service.Power, Efficiency: .8)]
        };
        Equipment Create(AssemblyDesign wiring, string vehicle)
        {
            Build version = build with { Design = wiring };
            wiring.Validate();
            Equipment.Validate(version);
            return new(version, AssemblyRuntime.Create(vehicle, version));
        }

        var sameSocket = shared with
        {
            Connections = shared.Connections.Select(c => c.To == "bus" ? c with { ToPort = "out" } : c).ToArray()
        };
        sameSocket.Validate();
        try
        {
            Equipment.Validate(build with { Design = sameSocket });
            throw new InvalidOperationException("Spare slots cannot make a power socket send and receive at once.");
        }
        catch (ArgumentException) { }

        // The shared 200 W path delivers 80 W. Radio reserves 20, drive uses 40 of 60.
        var left = Create(shared, "a");
        var right = Create(shared, "b");
        left.SetExternalPower(false);
        var interrupted = left.Plan(true, true);
        var plan = right.Plan(true, true);
        Check.That(!interrupted.Radio && interrupted.DriveWatts == 0 && left.TrySample() &&
            plan.Radio && plan.DriveWatts == 60 && plan.LimitInterval(2_000_000, 40) == 1_000_000,
            "A switch affects one instance and only consumers on its path. Fuel includes actual draw and idle.");
        plan.Consume(250_000, 40);
        var resumed = Create(shared, "b");
        resumed.Restore(Scenario.Read<EquipmentState>(Scenario.Write(right.Capture())));
        plan = resumed.Plan(true, true);
        Check.That(plan.LimitInterval(1_000_000, 40) == 750_000, "Restoring cannot refill a running generator.");
        plan.Consume(750_000, 40);
        Check.That(!resumed.Plan(true, true).Radio && resumed.Sources.Single(s => s.Id == "generator")
            is { Running: false, FuelMl: 0 } && left.Sources.Single(s => s.Id == "generator").FuelMl == .155m,
            "Exhaustion stops the generator without draining the disconnected twin.");

        // 114 W / 95% + 5 W idle = 125 W. Rounding the reciprocal first leaves phantom fuel.
        var exact = Create(design with
        {
            Parts = design.Parts.Select(p => p.Id == "camera"
                ? p with { Profile = p.Profile with { Power = new(DemandWatts: 114) } } : p).ToArray(),
            Connections = design.Connections.Select(c => c.Service == Service.Power && c.To == "camera"
                ? c with { From = "generator", Efficiency = .95 } : c).ToArray()
        }, "exact");
        var draw = exact.Plan(false, false);
        Check.That(draw.LimitInterval(16_000_001, 0) == 16_000_000, "2 kJ must last exactly 16 s at 125 W.");
        draw.Consume(15_999_999, 0);
        draw = exact.Plan(false, false);
        Check.That(draw.HasPower("camera") && draw.LimitInterval(2, 0) == 1, "Keep the last powered microsecond.");
        draw.Consume(1, 0);
        Check.That(!exact.Plan(false, false).HasPower("camera"), "A rounding residue must not power another step.");

        // The actuator keeps its own supply, but its control path runs through the camera.
        var joint = new Part("joint", PartTemplates.Create(PartKind.Joint), "hull", "deck", new(0, 0, 1));
        var relay = Create(design with
        {
            Parts = [.. design.Parts, joint],
            Connections = [.. design.Connections, new("camera", "bus", "joint", "bus", Service.Control),
                new("battery", "out", "joint", "in", Service.Power)]
        }, "relay");
        var request = new Dictionary<string, double> { [joint.Id] = joint.Profile.Joint!.Watts };
        var live = relay.Assembly.Design;
        relay.Assembly.Design = live.Cut(live.Connections.Single(c => c.Service == Service.Power && c.To == "camera"));
        long before = relay.EnergyUj;
        var held = relay.Plan(false, false, request);
        held.Consume(100_000, 0);
        Check.That(!held.HasPower(joint.Id) && relay.EnergyUj == before,
            "A zero-standby relay must have power before a downstream mechanism can run or consume energy.");
        var sending = relay.Plan(false, false, request, new Dictionary<string, double> { ["controller"] = 5 });
        sending.Consume(100_000, 0);
        relay.Assembly.Design = live;
        Check.That(!sending.HasPower(joint.Id) && sending.HasPower("controller") && relay.EnergyUj == before - 500_000 &&
            relay.Plan(false, false, request).HasPower(joint.Id),
            "Bill the independent terminal once while held. The actuator can restart after reconnection.");

        var battery = design.Get("battery");
        var storage = new PowerProfile(build.Assembly.ShotUj, 100, ChargeWatts: 10, EfficiencyPercent: 80);
        battery = battery with { Profile = battery.Profile with { Power = storage } };
        var charging = Create(design with
        {
            Parts = [.. design.Parts.Where(p => p.Id != battery.Id && p.Id != generator.Id), generator, battery],
            Connections = [.. design.Connections, new("generator", "out", "battery", "in", Service.Power, Efficiency: .5)]
        }, "c");
        Check.That(charging.TryFire() && charging.EnergyUj == 0, "A connected generator is not a full battery.");
        charging.Plan(false, false).Consume(250_000, 0);
        Check.That(charging.EnergyUj == 2_000_000 && charging.Plan(false, false).LimitInterval(500_000, 0) == 375_000,
            "Transfer and charging losses constrain replenishment to 8 W up to capacity.");
        charging.Plan(false, false).Consume(375_000, 0);
        charging.Plan(false, false).Consume(125_000, 0);
        Check.That(charging.EnergyUj == storage.CapacityUj &&
            charging.Sources.Single(s => s.Id == "generator").FuelMl == .13875m,
            "Full storage must stop the transfer while the running generator still consumes idle fuel.");
    }
}
