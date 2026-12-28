using static Nrtk.SensorChannel;

namespace Nrtk;

static class FieldAirChecks
{
    public static void Run()
    {
        string[] expected =
        [
            "air-upyr", "air-vt40", "air-gortenzia", "air-kvn", "air-perun", "air-pchelka-carrier",
            "air-motylek", "air-supercam-s350", "air-vampire", "air-kazhan", "air-heavy-shot",
            "air-ayudag6", "air-r18", "air-nemesis", "air-queen-hornet", "air-vyriy10", "air-shrike",
            "air-velykyi-banderyk", "air-bm24", "air-tor-a", "air-mini-shark", "air-mavic3",
            "air-matrice300", "air-matrice30", "air-autel-evo2", "air-anafiusa", "air-anafiukr",
            "air-vector", "air-flyeye", "air-blackhornet3", "air-skydio-x10d", "air-neros-archer",
            "air-reliant", "air-malloy-t150", "air-malloy-t600", "air-windracers-ultra", "air-tekever-ar3",
            "air-scimitar", "air-togan", "air-togan-m", "air-kargufpv", "air-boyga-b", "air-baha",
            "air-alpin-2", "air-saka"
        ];
        var air = FieldCatalog.All.Where(p => p.Domain == FieldDomain.Air).ToArray();
        Check.That(air.Select(p => p.SourceId).ToHashSet().SetEquals(expected),
            "Every air reference needs an analogue. Excluded candidates are not catalog entries.");
        FieldPreset Pick(string key, string? variant = null) =>
            air.Single(p => p.SourceId == key && p.Variant == variant);
        foreach (var p in air)
        {
            var b = FieldCatalog.Create(p);
            Check.That(p.Frame switch
            {
                FrameKind.Copter => p.Count is 4 or 6 or 8 && b.Flight is { Hover: not null, Wing: null },
                FrameKind.Helicopter => p.Count == 1 && b.Flight is { Hover: not null, Wing: null },
                FrameKind.Wing => b.Flight is { Hover: null, Wing: not null },
                FrameKind.Vtol => b.Flight is { Hover: not null, Wing: not null, ToWing: not null, ToHover: not null },
                _ => false
            }, $"{p.Name}: airframe and available flight modes must agree.");
        }

        Check.That(Pick("air-kazhan", "620").Count == 4 && Pick("air-kazhan", "630").Count == 6 &&
            Pick("air-kazhan", "E620").Count == 4 && Pick("air-r18").Count == 8 &&
            Pick("air-malloy-t150", "T-150") is { Count: 8, Style: BodyStyle.Coaxial } &&
            Pick("air-supercam-s350", "S350").Style == BodyStyle.FlyingWing,
            "The exhibition card, later designs and real differences in layout must remain distinct.");
        Check.That(Pick("air-mavic3", "Mavic 3").Channels.SequenceEqual([Visual]) &&
            Pick("air-mavic3", "Mavic 3 Pro").RangeM > Pick("air-mavic3", "Mavic 3E").RangeM &&
            air.Where(p => p.SourceId == "air-mavic3" && p.Channels.Contains(Heat)).Single().Variant == "Mavic 3T" &&
            !Pick("air-matrice30", "M30").Channels.Contains(Heat) &&
            Pick("air-matrice30", "M30T").Channels.SequenceEqual([Visual, Heat, Rangefinder]) &&
            Pick("air-saka", "Дневной").Channels.SequenceEqual([Visual]) &&
            Pick("air-saka", "Тепловизионный").Channels.SequenceEqual([Heat]),
            "Do not merge mutually exclusive optics or grant thermal imaging to every family member.");
        var trainer = FieldCatalog.Create(Pick("air-malloy-t600"));
        var transport = FieldCatalog.Create(Pick("air-malloy-t150", "T-150"));
        Check.That(trainer.Assembly.Charges == 0 && trainer.Design.Owner(FunctionKind.Payload) == null &&
            trainer.Design.Get("cargo").Cargo && trainer.Design.OnBoard("cargo") &&
            trainer.Design.MassKg("cargo") > transport.Design.MassKg("cargo"),
            "The T-600 carries a heavier inert training load than the T-150 and cannot deliver damage.");
        var carrier = FieldCatalog.Create(Pick("air-bm24"));
        var child = FieldCatalog.Create(Pick("air-saka", "Дневной"));
        var port = carrier.Design.PortOf("cradle", "top");
        double mass = child.Design.MassKg(child.Design.Root.Id);
        Check.That(carrier.Radio.BytesPerSecond > child.Radio.BytesPerSecond &&
            carrier.Design.Linked("controller", "cradle", Service.Control) &&
            port.MaxKg >= mass && carrier.Design.CapacityKg - carrier.Design.LoadKg >= mass &&
            Pick("air-boyga-b", "Сброс") is { Kit: KitKind.Drop, Charges: > 0 } &&
            Pick("air-boyga-b", "Носитель") is { Kit: KitKind.Carrier, Charges: 0 } &&
            Pick("air-reliant", "ISR").Kit == KitKind.Scout && Pick("air-reliant", "AUSA 2025").Kit == KitKind.Carrier,
            "A carrier needs real spare capacity. Alternate cargo and observation modules stay separate.");
        Fly(FieldCatalog.Create(Pick("air-baha")), carrier);
    }

    private static void Fly(Build hybrid, Build carrier)
    {
        var s = Scenario.Read<Scenario>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "pass.json")));
        var setup = s with
        {
            DurationUs = 10_000_000,
            Vehicles =
            [
                s.Vehicles[0] with { BuildId = hybrid.Id, Version = hybrid.Version, Start = new(new(20, 80), 0) },
                s.Vehicles[1] with { BuildId = carrier.Id, Version = carrier.Version, Start = new(new(140, 90), Math.PI) }
            ],
            Actors =
            [
                s.Actors[0] with { Local = true, CanUsePayload = false, Destination = new(134, 80),
                    Flight = new(AirMode.Wing, 9, 1, LaunchAction.Vertical) },
                s.Actors[1] with { Local = true, CanUsePayload = false, Destination = new(45, 90),
                    Flight = new(AirMode.Hover, 4, 1, LaunchAction.Vertical) }
            ],
            Goals = [.. s.Goals.Select(g => g with { Function = FunctionKind.Camera })]
        };
        using var episode = Episode.Load(Scenario.Write(new Catalog(2, [hybrid, carrier])), Scenario.Write(setup));
        episode.RunToEnd();
        var aircraft = episode.Machines;
        Check.That(aircraft[0] is { Flight.Mode: AirMode.Wing, Z: > 0, Pose.Position.X: > 20 } &&
            aircraft[1] is { Flight.Mode: AirMode.Hover, Z: > 0, Pose.Position.X: < 140 } &&
            aircraft[0].EnergyUj < hybrid.Assembly.Battery.CapacityUj &&
            aircraft[1].EnergyUj < carrier.Assembly.Battery.CapacityUj,
            "The VTOL must switch to wing flight while the empty carrier flies independently on rotor power.");
    }
}
