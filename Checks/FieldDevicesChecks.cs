using static Nrtk.SensorChannel;

namespace Nrtk;

static class FieldDevicesChecks
{
    public static void Run()
    {
        var devices = FieldCatalog.All.Where(p => p.Domain == FieldDomain.Device).ToLookup(p => p.SourceId);
        string[] sources = [
            "ardronis-detect", "aartos-hawk-t1", "discovair-g2-plus", "spynel-x", "wingman", "pitbull-101",
            "hydra300", "rf360", "titan4", "titan-sv", "ranger-hdc-mr", "dronebuster4", "bulat4", "asel-h245",
            "ten4", "surikat", "serp-vs6d", "ataka-shorokh", "tsukorok", "obriy14c", "kvertus-azimuth",
            "kvertus-counterfpv", "zvook", "fenek", "ihasavar", "ihtar-mobile", "kapan", "mirket", "seda-100-cuav"
        ];
        Check.That(devices.Count == sources.Length && sources.All(id => devices.Contains("sensor-" + id)),
            "The device catalog must cover every collected example.");

        void Pair(string id, string first, string second)
        {
            var pair = devices["sensor-" + id];
            var a = pair.Single(p => p.Variant == first);
            var b = pair.Single(p => p.Variant == second);
            Check.That(a.BuildId != b.BuildId && a.Minutes != b.Minutes &&
                FieldCatalog.Create(a).Assembly.Battery != FieldCatalog.Create(b).Assembly.Battery,
                $"Both editions of {id} must be playable with distinct reserves.");
        }
        Pair("wingman", "103", "105");
        Pair("rf360", "RF-360", "RF-360T");
        Pair("titan-sv", "DIVR MKII", "MPV3");
        Pair("ten4", "V4", "V4 Про");
        Pair("kvertus-counterfpv", "Без встроенной батареи", "С батареей");
        Pair("zvook", "Сетевой", "Переносной");
        Check.That(devices.Sum(d => d.Count()) == 35, "Translations and parts of one kit are not separate editions.");

        foreach (string id in sources)
        foreach (var preset in devices["sensor-" + id])
        {
            var build = FieldCatalog.Create(preset);
            bool pure = id is "pitbull-101" or "kvertus-counterfpv" or "ihasavar";
            bool combined = id is "titan4" or "dronebuster4" or "surikat" or "serp-vs6d" or "ihtar-mobile" or "kapan";
            SensorChannel[] expected = id switch
            {
                "ihtar-mobile" or "kapan" => [Radar, Visual, Heat],
                "discovair-g2-plus" => [Sound, Visual],
                "spynel-x" or "ranger-hdc-mr" => [Heat],
                "ataka-shorokh" or "zvook" or "fenek" or "seda-100-cuav" => [Sound],
                _ when pure => [],
                _ => [Radio]
            };
            Check.That(build.Design.Owner(FunctionKind.Payload) == null && build.Assembly.Charges == 0 &&
                (build.Flight != null) == (id == "aartos-hawk-t1") &&
                build.Design.Parts.Any(p => p.Profile.Suppression != null) == (pure || combined) &&
                (build.Design.Owner(FunctionKind.Camera) == null) == pure &&
                (pure || build.Sensors.Select(s => s.Channel).SequenceEqual(expected)),
                $"{id}: preserve the receiver, active measurement and interference roles independently.");
            if (expected is [Radio])
            {
                var receiver = build.Sensors.Single();
                bool area = id == "aartos-hawk-t1";
                bool direction = id is "hydra300" or "rf360" or "kvertus-azimuth";
                Check.That((receiver.Automatic!.Locate > 0) == (area || direction) && receiver.BearingOnly == !area,
                    $"{id}: only the designated receivers automatically estimate direction or position.");
            }
        }

        Build Device(string id) => FieldCatalog.Create(devices["sensor-" + id].Single());
        var receiverOnly = Device("ardronis-detect");
        var example = Scenario.Read<Scenario>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "pass.json")));
        ActorView Sample(Build sender)
        {
            var setup = example with
            {
                Seed = 2,
                Actors = [.. example.Actors.Select(a => a with { CanDrive = false, CanUsePayload = false, Local = true })],
                Vehicles = [
                    example.Vehicles[0] with { BuildId = receiverOnly.Id, Start = new(new(20, 80), 0) },
                    example.Vehicles[1] with { BuildId = sender.Id, Start = new(new(30, 80), 0) }]
            };
            using var episode = Episode.Load(Scenario.Write(new Catalog(2, [receiverOnly, sender])), Scenario.Write(setup));
            return episode.View(setup.Actors[0].Actor);
        }
        Check.That(Sample(Device("kapan")).Observations is [{ Channel: Radio, Area: null, Sector: null }] &&
            Sample(Device("spynel-x")).Observations.Count == 0,
            "Without data traffic the passive receiver notices the active radar, but not a passive thermal camera.");
    }
}
