using static System.FormattableString;

namespace Nrtk;

internal sealed partial class BattleUnit
{
    // One burst per receiver, transmitter and interval. World identities stay in this cache.
    public Dictionary<string, Dictionary<string, Signal>> Intercepts = [];

    // Unpaid signals belong to a continuously operating receiver, not its slot.
    public void DiscardCaptures(string part)
    {
        Intercepts.Remove(part);
        Impacts.RemoveAll(s => s.Part == part);
    }

    public void DiscardInterruptedCaptures()
    {
        if (Intercepts.Count == 0 && Impacts.Count == 0) return;
        var power = Allocate();
        foreach (var id in Equipment.Cameras)
            if (DeviceProblem(FunctionKind.Camera, power, id) != null) DiscardCaptures(id);
    }
}

public sealed partial class Episode
{
    // Reuse contact geometry across channels at a single instant. A loose part
    // can obscure its original carrier, so it remains in every path.
    private sealed class SensorPaths(BattleUnit[] units, Obstacle[] shared)
    {
        private readonly Dictionary<BattleUnit, Obstacle[]> bodies = units.Length > 2
            ? units.ToDictionary(v => v, v => v.Bodies()) : [];
        private readonly Dictionary<(BattleUnit, BattleUnit), Obstacle[]> paths = [];

        public Obstacle[] Between(BattleUnit observer, BattleUnit source)
        {
            if (bodies.Count == 0) return shared;
            if (!paths.TryGetValue((observer, source), out var cover))
                paths[(observer, source)] = cover = [.. shared,
                    .. bodies.Where(p => p.Key != observer && p.Key != source).SelectMany(p => p.Value)];
            return cover;
        }

        public Obstacle[] Between(BattleUnit observer, string receiver, BattleUnit? source, string? emitter = null)
        {
            bool mounted = observer.Design.OnBoard(receiver);
            bool local = source != null && (emitter == null || source.Design.OnBoard(emitter));
            if (mounted && local) return Between(observer, source!);

            // A loose antenna or camera can be hidden by its carrier, but not by its own casing.
            var from = mounted ? null : Obstacle.From(observer.World(receiver), observer.Design.Get(receiver).Profile);
            var to = local || source == null ? null : Obstacle.From(source.World(emitter!), source.Design.Get(emitter!).Profile);
            return [.. shared.Where(o => o != from && o != to),
                .. units.Where(v => (!mounted || v != observer) && (!local || v != source))
                    .SelectMany(v => v.Bodies()).Where(o => o != from && o != to)];
        }
    }

    private void ObserveRadio(IEnumerable<RadioEndpoint> active)
    {
        SensorPaths? paths = null;
        foreach (var source in active)
        foreach (var u in units)
        {
            if (source.Side == u.Side) continue;
            foreach (var receiver in u.Build.Sensors)
            {
                if (receiver.Channel != SensorChannel.Radio || source.Signature.Band != receiver.Band ||
                    u.Build.SensorPart(receiver) is not { } id ||
                    u.Intercepts.TryGetValue(id, out var signals) && signals.ContainsKey(source.Id) ||
                    u.DeviceProblem(FunctionKind.Camera, u.Power, id) != null) continue;
                paths ??= new(units, Obstacles());
                if (CaptureSignal(u, receiver, source.Position, source.Signature.Radio, "Передача данных",
                    paths.Between(u, id, source.Unit, source.Part), targetVehicle:
                        source.Unit is { } unit && unit.Design.OnBoard(source.Part) ? unit.Vehicle : null)
                    is not { } signal) continue;
                if (signals == null) u.Intercepts[id] = signals = [];
                signals.Add(source.Id, signal);
            }
        }
    }

    private void SampleSensors()
    {
        // Admit each suite once before tracing emissions. The order of vehicles
        // must not decide whether an active device is visible in this interval.
        var ready = new List<(BattleUnit Unit, HashSet<string> Cameras, string? Problem)>();
        foreach (var u in units)
        {
            var power = u.Allocate();
            string? controller = u.Unavailable(FunctionKind.Controller, power);
            if (controller != null && controller != u.SampleProblem)
                journal.Add(NowUs, "sample.missed", u.Vehicle, $"Нет снимка · контроллер · {controller}");
            u.SampleProblem = controller;
            if (controller != null) continue;

            var cameras = new HashSet<string>();
            string? problem = "Устройство не установлено";
            foreach (string id in u.Equipment.Cameras)
            {
                problem = u.DeviceProblem(FunctionKind.Camera, power, id);
                if (problem != null) continue;
                if (u.Equipment.TrySample(id)) cameras.Add(id);
                else problem = "Нет питания";
            }
            ready.Add((u, cameras, cameras.Count == 0 ? problem : null));
        }

        var paths = new SensorPaths(units, Obstacles());
        (BattleUnit Unit, string Part, string Kind)[]? machinery = null;
        foreach (var (u, cameras, problem) in ready)
        {
            var detections = new List<Observation>();
            var signals = new List<Signal>();
            double raw = 0;
            int measurement = 0;
            void Record(SensorProfile sensor, Signal? signal)
            {
                if (signal == null) return;
                if (sensor == u.Build.Sensors[0]) raw = Math.Max(raw, signal.Raw);
                if (!sensor.Active && Scenario.Actors.Any(a => a.Vehicle == u.Vehicle && a.Interpretation != null)) signals.Add(signal);
                if (signal.Process(u.Vehicle, measurement++, false, sensor.EffectiveProcessing, random)
                    is { } report)
                {
                    detections.Add(report);
                    RecordResearchDetection(u.Vehicle, signal, report);
                }
            }

            if (problem == null)
            {
                // Passive signals precede active returns so their measurement
                // indices survive transfer even when the device misses one.
                foreach (var sensor in u.Build.Sensors.OrderBy(s => s.Active))
                {
                    if (u.Build.SensorPart(sensor) is not { } id || !cameras.Contains(id)) continue;
                    if (sensor.Channel == SensorChannel.Radio)
                    {
                        if (u.Intercepts.TryGetValue(id, out var bursts))
                            foreach (var signal in bursts.Values) Record(sensor, signal);
                        foreach (var (other, emitters, _) in ready)
                        {
                            if (other.Side == u.Side) continue;
                            foreach (var emitter in emitters)
                                if (other.Build.Sensors.Any(s => s.Active && s.Band == sensor.Band &&
                                    other.Build.SensorPart(s) == emitter))
                                    Record(sensor, CaptureSignal(u, sensor, other.World(emitter), 1, "Измерительное излучение",
                                        paths.Between(u, id, other, emitter), targetVehicle:
                                            other.Design.OnBoard(emitter) ? other.Vehicle : null));
                        }
                        continue;
                    }
                    foreach (var target in units)
                        if (target.Side != u.Side)
                            Record(sensor, Measure(u, sensor, target, paths.Between(u, id, target)));
                    if (sensor.Channel is SensorChannel.Sound or SensorChannel.Vibration)
                    {
                        foreach (var pulse in u.Impacts)
                            if (pulse.Part == id && pulse.Channel == sensor.Channel) Record(sensor, pulse);
                        machinery ??= [.. OperatingMachines()];
                        foreach (var (source, part, kind) in machinery)
                        {
                            if (source.Side == u.Side) continue;
                            bool grounded = GroundCoupled(source, part);
                            if (sensor.Channel == SensorChannel.Vibration && !grounded) continue;
                            var profile = source.Build.Signature;
                            double level = sensor.Channel == SensorChannel.Sound ? profile.Sound : profile.Vibration;
                            Record(sensor, CaptureSignal(u, sensor, source.World(part), level, kind,
                                paths.Between(u, id, source, part), altitude: !grounded,
                                targetVehicle: source.Design.OnBoard(part) ? source.Vehicle : null));
                        }
                    }
                    if (Fields.Obstacles.Count > 0 && (sensor.Channel == SensorChannel.Visual || sensor.Active))
                    {
                        var cover = paths.Between(u, id, null);
                        foreach (var site in Fields.ActiveSites)
                            if (site.Hazard == null) Record(sensor, Measure(u, sensor, site, cover));
                    }
                }
            }

            var contact = Contact.LatestTarget(detections);
            var self = Navigate(u);
            var reading = new Reading(self, contact, raw) { Detections = [.. detections], Signals = [.. signals] };
            string result = problem ?? (detections.Count == 0 ? "отметки нет" : "отметка есть");
            journal.Add(NowUs, "sample", u.Vehicle,
                Invariant($"Снимок №{self.Sequence} · сигнал {raw:0.###} · {result}"));
            SubmitReading(u, reading);
        }

        foreach (var u in units)
        {
            u.Intercepts.Clear();
            u.Impacts.Clear();
        }
    }

    private IEnumerable<(BattleUnit Unit, string Part, string Kind)> OperatingMachines()
    {
        foreach (var u in units)
        {
            foreach (var source in u.Equipment.Sources)
                if (source.Running && u.Design.Get(source.Id).Profile.Kind == PartKind.Generator)
                    yield return (u, source.Id, "Работа генератора");

            // Requests also includes suspended operations. Only a powered actuator moves.
            foreach (string part in u.Mechanics.Requests.Keys)
                if (u.Allocate().HasPower(part))
                    yield return (u, part, "Работа механизма");
        }
        foreach (var work in Fields.Work)
        {
            var u = Unit(work.Vehicle);
            if (work.Part is { } part && u.Controlled(FunctionKind.Payload, u.Allocate(), part))
                yield return (u, part, "Работа инструмента");
        }
    }

    private bool GroundCoupled(BattleUnit unit, string id)
    {
        var design = unit.Design;
        if (design.OnBoard(id)) return Contacts.OnGround(unit, Terrain);
        // A cable passes data or power, not the carrier's contact with the ground.
        var root = design.Get(id);
        while (root.Parent is { } parent && parent != design.Root.Id) root = design.Get(parent);
        var body = Obstacle.From(unit.World(root.Id), root.Profile);
        double bottom = body.Bottom(Terrain);
        return Math.Abs(bottom - Terrain.ContactHeight(body.Center, bottom)) <= Contacts.Precision;
    }

    private Telemetry Navigate(BattleUnit u)
    {
        var navigation = u.Build.Navigation;
        double availability = navigation.Availability;
        if (navigation.Band is int band)
            availability *= Reception(u.Position, band, navigation.Resistance, s => s.Navigation);
        bool available = Signal.Succeeds(availability, random);
        double error = u.Build.Camera.NavigationErrorMeters + navigation.DriftMPerSecond * (NowUs / 1e6);
        var pose = available ? u.Pose with { Position = Signal.Estimate(u.Pose.Position, error, random) } : default;
        double? altitude = null;
        if (available)
        {
            if (u.Build.Flight != null || u.Position.Z > Terrain.HeightAt(u.Pose.Position) + 1e-4)
                altitude = u.Position.Z + (random.NextDouble() * 2 - 1) * error;
            else if (Terrain.Contains(pose.Position)) altitude = Terrain.HeightAt(pose.Position);
        }
        var state = u.Inspect();
        return new(u.Vehicle, NowUs / Second + 1, NowUs, pose, state.EnergyUj,
            state.HasPayload ? state.Charges : 0, state.Drive, state.Camera, state.Payload, u.Result,
            available ? error : 0, state.HasBattery, state.HasPayload)
        {
            Devices = [.. u.Devices(u.Allocate())],
            NavigationAvailable = available, NavigationUs = available ? NowUs : null,
            AltitudeM = altitude, Ground = state.Ground, Flight = state.Flight, Guidance = state.Guidance
        };
    }

    private static Transform3 Aperture(BattleUnit u, SensorProfile sensor) => u.World(u.Build.SensorPart(sensor)!);

    private Signal? Measure(BattleUnit observer, SensorProfile sensor, BattleUnit target, Obstacle[] cover)
    {
        var signature = target.Build.Signature;
        var root = target.Design.Root;
        var source = target.World(root.Id);
        bool airborne = target.Position.Z > Terrain.HeightAt(target.Pose.Position) + 1e-4;
        bool running = target.Velocity != default || target.Watts > target.Build.DriveFloorWatts;
        var type = target.Build.Flight != null ? "Воздушная платформа" :
            target.Design.Owner(FunctionKind.Drive) == null ? "Станция" : "Наземная платформа";
        double level = 1;
        switch (sensor.Channel)
        {
            case SensorChannel.Visual:
                level = Math.Min(1, Math.Max(root.Profile.LengthM, root.Profile.WidthM) / 1.6);
                break;
            case SensorChannel.Heat:
                level = signature.Heat * (1 - signature.HeatMask) * (running ? 1 : .5);
                break;
            case SensorChannel.Sound:
                if (!running) return null;
                type = airborne ? "Шум полёта" : "Шум двигателя";
                level = signature.Sound;
                break;
            case SensorChannel.Vibration:
                if (!running || !Contacts.OnGround(target, Terrain)) return null;
                type = "Движение";
                level = signature.Vibration;
                break;
        }
        return CaptureSignal(observer, sensor, source, level, type, cover, root.Profile.HeightM, airborne || sensor.Active,
            targetVehicle: target.Vehicle);
    }

    private Signal? Measure(BattleUnit observer, SensorProfile sensor, FieldSite site, Obstacle[] cover)
    {
        var body = site.Body;
        var center = new Transform3(body.Center.X, body.Center.Y, body.Bottom(Terrain) + body.Height / 2);
        var type = site.Kind switch
        {
            SiteKind.Barrier => "Заслон",
            SiteKind.Rubble => "Завал",
            SiteKind.Net => "Сетка",
            _ => throw new ArgumentOutOfRangeException(nameof(site))
        };
        // Trace to the middle of each height third. A sample at the base
        // would always coincide with the ground for a standing obstacle.
        return CaptureSignal(observer, sensor, center, Math.Min(1, 2 * body.Radius / 1.6), type,
            [.. cover.Where(o => !ReferenceEquals(o, body))], body.Height * (2d / 3), sensor.Active,
            environmental: true);
    }

    private Signal? CaptureSignal(BattleUnit observer, SensorProfile sensor, Transform3 source, double level,
        string kind, Obstacle[] cover, double height = 0, bool altitude = false, bool environmental = false,
        string? targetVehicle = null)
    {
        var camera = observer.Build.Camera;
        var origin = Aperture(observer, sensor);
        Point from = new(origin.X, origin.Y), to = new(source.X, source.Y);
        double distance = double.Hypot(from.DistanceTo(to), source.Z - origin.Z);
        double raw = level * (sensor.Quality ?? camera.Quality) * (1 - distance / (sensor.RangeM ?? camera.RangeMeters));
        if (raw <= 0 || !Terrain.Contains(from) || !Terrain.Contains(to)) return null;
        double forest = Terrain.PathLength(from, to, SurfaceKind.Forest);
        var sky = Scenario.Environment.At(NowUs);
        bool Clear(double z) => Terrain.ClearRay(from, origin.Z, to, z, cover);
        int Walls() => Terrain.Blockers(from, origin.Z, to, source.Z, cover);
        switch (sensor.Channel)
        {
            case SensorChannel.Visual:
                // Three height samples approximate partial cover. No second wall penalty.
                int visible = (Clear(source.Z) ? 1 : 0) + (Clear(source.Z - height / 2) ? 1 : 0)
                    + (Clear(source.Z + height / 2) ? 1 : 0);
                raw *= visible / 3d * Math.Pow(.90, forest) * Fields.Light(to, source.Z, NowUs, sky.Daylight)
                    * Fields.Visibility(from, origin.Z, to, source.Z, NowUs);
                break;
            case SensorChannel.Heat:
                raw *= Clear(source.Z) ? Math.Pow(.92, forest) : 0;
                break;
            case SensorChannel.Sound:
                raw *= Math.Pow(.98, forest) * Math.Pow(.55, Walls());
                break;
            case SensorChannel.Vibration:
                if (!GroundCoupled(observer, observer.Build.SensorPart(sensor)!)) return null;
                raw *= Math.Pow(.99, forest) * Math.Pow(.7, Terrain.PathLength(from, to, SurfaceKind.Water))
                    * Math.Pow(.8, Walls());
                break;
            case SensorChannel.Radio:
                raw *= Math.Pow(.995, forest) * Math.Pow(.65, Walls())
                    * Reception(origin, sensor.Band, sensor.Resistance, s => s.Scanner);
                break;
            case SensorChannel.Radar:
                raw *= Clear(source.Z) ? Math.Pow(.98, forest) : 0;
                break;
            case SensorChannel.Lidar:
            case SensorChannel.Rangefinder:
                raw *= Clear(source.Z) ? Math.Pow(.90, forest) : 0;
                break;
        }
        if (sensor.Channel is SensorChannel.Visual or SensorChannel.Lidar or SensorChannel.Rangefinder)
            raw *= (1 - sky.Fog) * (1 - sky.CloudLoss(origin.Z, source.Z));
        // Freeze the receiver's limits in the measurement, independent of either processing profile.
        return raw > 0 ? new(sensor.Channel, NowUs, raw, kind, source, origin,
            sensor.ErrorM ?? camera.ErrorMeters, sensor.BearingOnly || sensor.RadioFix == RadioFix.Bearing,
            altitude, observer.Build.SensorPart(sensor), DetectionOnly: sensor.RadioFix == RadioFix.None,
            Environmental: environmental) { TargetVehicle = PlayerSide == null ? targetVehicle : null } : null;
    }
}
