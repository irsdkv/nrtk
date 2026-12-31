using System.Collections.Immutable;
using System.Globalization;

namespace Nrtk;

public readonly record struct MapArea(double West, double North, double East, double South)
{
    public bool Contains(Point p) => p.X >= West && p.X <= East && p.Y >= North && p.Y <= South;
}

public sealed record GridCell(string Address, MapArea Bounds)
{
    public Point Center => new((Bounds.West + Bounds.East) / 2, (Bounds.North + Bounds.South) / 2);
}

// Model Y points down. Grid row numbers point north, independently of zoom.
public sealed record GameGrid(double WidthM, double HeightM, double StepM)
{
    public int Columns => (int)Math.Ceiling(WidthM / StepM);
    public int Rows => (int)Math.Ceiling(HeightM / StepM);
    public Point Origin => new(0, HeightM);

    public static GameGrid For(Terrain terrain)
    {
        double step = Terrain.Grid;
        while (Math.Max(terrain.Width, terrain.Height) / step > 20) step *= 2;
        return new(terrain.Width, terrain.Height, step);
    }

    public GridCell? At(Point p)
    {
        if (!double.IsFinite(p.X + p.Y) || p.X < 0 || p.Y < 0 || p.X > WidthM || p.Y > HeightM) return null;
        int column = Math.Min((int)(p.X / StepM), Columns - 1);
        int row = Math.Min((int)((HeightM - p.Y) / StepM), Rows - 1);
        return Cell(column, row);
    }

    public GridCell? Find(string address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var value = address.Trim().ToUpperInvariant();
        int letters = 0, column = 0;
        while (letters < value.Length && value[letters] is >= 'A' and <= 'Z')
        {
            if (column > Columns) return null;
            column = column * 26 + value[letters++] - 'A' + 1;
        }
        if (letters == 0 || !int.TryParse(value.AsSpan(letters), NumberStyles.None,
                CultureInfo.InvariantCulture, out int row) || column < 1 || column > Columns || row < 1 || row > Rows)
            return null;
        return Cell(column - 1, row - 1);
    }

    public GridCell Cell(int column, int row)
    {
        if ((uint)column >= (uint)Columns || (uint)row >= (uint)Rows) throw new ArgumentOutOfRangeException();
        string name = "";
        for (int number = column + 1; number > 0; number = (number - 1) / 26)
            name = (char)('A' + (number - 1) % 26) + name;
        return new(name + (row + 1).ToString(CultureInfo.InvariantCulture),
            new(column * StepM, Math.Max(0, HeightM - (row + 1) * StepM),
                Math.Min(WidthM, (column + 1) * StepM), HeightM - row * StepM));
    }
}

public sealed record TravelProfile(string Vehicle, DriveProfile Drive, FlightProfile? Flight, bool Mobile)
{
    // Announced deployment data is not a later position report. Stored equipment
    // has no deployed start, even if its placement has warehouse coordinates.
    public Point? InitialPosition { get; init; }
    public bool InitiallyDeployed { get; init; } = true;
}

public sealed partial record ActorView
{
    // Initial permitted configuration, never a live damage, load or location lookup.
    public ImmutableArray<TravelProfile> TravelProfiles { get; init; } = [];
}

public sealed record RouteUncertainty(Point From, Point To, string Reason);
public sealed record KnownTravelState(Telemetry State, long ReceivedUs, string Source);
public sealed record TravelEvidence(string Source, long? SampleUs, long? ReceivedUs, long? AgeUs,
    bool? DriveAvailable)
{
    public long? PositionSampleUs { get; init; }
    public long? PositionAgeUs { get; init; }
}
public sealed record RouteEstimate(bool Ok, string? Reason, Point[] Points, double LengthM, double Seconds,
    RouteUncertainty[] UncertainSegments)
{
    public string StartSource { get; init; } = "specified-point";
    public TravelEvidence StateEvidence { get; init; } = new("unconfirmed", null, null, null, null);
}
public sealed record CoverEstimate(Point Destination, RouteEstimate Route, string Source);
public sealed record MapHeight(Point Position, double HeightM);
public sealed record CommandMapView(string MapId, string Name, MapArea Bounds, GameGrid Grid,
    IReadOnlyList<MapHeight> Heights, IReadOnlyList<SurfacePatch> Surfaces, IReadOnlyList<Landmark> Landmarks,
    string Knowledge);

// These queries deliberately have no Episode parameter. A hidden live object can
// neither alter the answer nor become a route refusal or a cover candidate.
public static class CommandMap
{
    public static Terrain? For(ActorView view) => view.Map is { } map && Terrain.MapIds.Contains(map.MapId)
        ? new(map.MapId) : null;

    public static CommandMapView? Map(ActorView view, MapArea? area = null,
        bool heights = true, bool surfaces = true, bool landmarks = true)
    {
        if (For(view) is not { } ground) return null;
        var bounds = area ?? new(0, 0, ground.Width, ground.Height);
        var samples = new List<MapHeight>();
        if (heights)
            for (int y = 0; y <= ground.Height; y += Terrain.Grid)
            for (int x = 0; x <= ground.Width; x += Terrain.Grid)
                if (bounds.Contains(new(x, y))) samples.Add(new(new(x, y), ground.HeightAt(new(x, y))));
        return new(ground.MapId, ground.Name, bounds, GameGrid.For(ground), samples,
            surfaces ? ground.Surfaces.Where(s => Intersects(new(s.X, s.Y, s.X + s.Width, s.Y + s.Height), bounds)).ToArray() : [],
            landmarks ? ground.Landmarks.Where(l => Intersects(new(l.Body.Center.X - l.Body.Radius,
                l.Body.Center.Y - l.Body.Radius, l.Body.Center.X + l.Body.Radius, l.Body.Center.Y + l.Body.Radius), bounds)).ToArray() : [],
            "Подготовленная известная география. Живые препятствия и техника в эту карту не входят. X — восток, Y — юг; A1 — юго-запад.");
    }

    private static bool Intersects(MapArea a, MapArea b) => a.West <= b.East && a.East >= b.West &&
        a.North <= b.South && a.South >= b.North;

    public static RouteEstimate Route(ActorView view, string vehicle, Point from, Point to)
    {
        if (For(view) is not { } ground) return Failed("Нет доступной карты.");
        if (!Finite(from) || !Finite(to) || !ground.Contains(from) || !ground.Contains(to))
            return Failed("Точки должны лежать в границах известной карты.");
        var profile = view.TravelProfiles.FirstOrDefault(p => p.Vehicle == vehicle);
        var state = State(view, vehicle);
        if (profile == null) return Failed("Нет разрешённой конфигурации этой машины.");
        var evidence = state == null ? new TravelEvidence("unconfirmed", null, null, null, null) :
            new(state.Source, state.State.SampleUs, state.ReceivedUs, view.NowUs - state.State.SampleUs, state.State.Drive);
        if (state != null && (state.State.NavigationUs ?? (state.State.NavigationAvailable ? state.State.SampleUs : (long?)null)) is long positionUs)
            evidence = evidence with { PositionSampleUs = positionUs, PositionAgeUs = view.NowUs - positionUs };
        if (!profile.Mobile) return Failed("В известной сборке нет функции движения.");
        if (state?.State.Drive == false)
            return Failed("Последнее полученное состояние: движение недоступно.") with { StateEvidence = evidence };
        if (profile.Flight != null)
        {
            var mode = state?.State.Flight?.Mode ?? view.Settings?.Flight?.Mode ??
                (profile.Flight.Hover != null ? AirMode.Hover : AirMode.Wing);
            var band = mode == AirMode.Hover ? profile.Flight.Hover : profile.Flight.Wing;
            if (band == null) return Failed("Режим полёта отсутствует в известной сборке.");
            double speed = band.Reference.Speed.Empty;
            if (speed <= 0) speed = band.Fast.Speed.Empty;
            return Estimate([from, to], from.DistanceTo(to) / speed,
                "Оценка полёта по начальной конфигурации: высота, взлёт, посадка, повороты, текущая нагрузка и живые препятствия не проверены.") with
                { StateEvidence = evidence };
        }
        return GroundRoute(ground, profile.Drive, from, to) with { StateEvidence = evidence };
    }

    public static CoverEstimate? Cover(ActorView view, string vehicle, Point from, Point threat, double maxSeconds)
    {
        if (!Finite(from) || !Finite(threat) || !double.IsFinite(maxSeconds) || maxSeconds < 0 ||
            For(view) is not { } ground || !ground.Contains(threat)) return null;
        var profile = view.TravelProfiles.FirstOrDefault(p => p.Vehicle == vehicle);
        if (profile == null || profile.Flight != null) return null;
        // Shelter is a known interruption of the low line of sight, not damage
        // immunity or a claim about the unseen opponent's actual equipment.
        var candidates = new List<(Point Point, string Source)> { (from, "известное текущее укрытие") };
        foreach (var landmark in ground.Landmarks)
        {
            var center = landmark.Body.Center;
            double distance = center.DistanceTo(threat);
            if (distance == 0) continue;
            double away = landmark.Body.Radius + profile.Drive.RadiusM + 1;
            candidates.Add((new(center.X + (center.X - threat.X) / distance * away,
                center.Y + (center.Y - threat.Y) / distance * away), landmark.Id));
        }
        double reach = maxSeconds * profile.Drive.SpeedMps;
        for (int i = 0; i < 16; i++)
        {
            double angle = i * Math.Tau / 16;
            foreach (double fraction in new[] { .5, 1d })
                candidates.Add((new(from.X + Math.Cos(angle) * reach * fraction,
                    from.Y + Math.Sin(angle) * reach * fraction), "известный рельеф"));
        }
        CoverEstimate? best = null;
        foreach (var candidate in candidates.OrderBy(c => c.Point.DistanceTo(from)).ThenBy(c => c.Source, StringComparer.Ordinal))
        {
            if (!ground.Contains(candidate.Point) || candidate.Point.DistanceTo(from) > reach ||
                ground.HasLineOfSight(threat, candidate.Point)) continue;
            var route = Route(view, vehicle, from, candidate.Point);
            if (!route.Ok || route.Seconds > maxSeconds || best != null && route.Seconds >= best.Route.Seconds) continue;
            best = new(candidate.Point, route, candidate.Source);
        }
        return best;
    }

    public static KnownTravelState? State(ActorView view, string vehicle)
    {
        var states = new List<KnownTravelState>();
        if (view.Self is { } self && self.Vehicle == vehicle && view.SelfReceivedUs is long received)
            states.Add(new(self, received, "telemetry"));
        foreach (var peer in view.Peers.Where(p => p.State.Vehicle == vehicle))
            states.Add(new(peer.State, peer.ReceivedUs, "telemetry"));
        foreach (var report in view.CommandReports)
            if (report.Telemetry is { } telemetry && telemetry.Vehicle == vehicle &&
                !report.Receipts.IsDefaultOrEmpty && report.Receipts[^1].Actor == view.Actor)
                states.Add(new(telemetry, report.Receipts[^1].ReceivedUs, "command-report"));
        return states.OrderByDescending(s => s.State.Sequence).ThenByDescending(s => s.State.SampleUs)
            .ThenBy(s => s.ReceivedUs).FirstOrDefault();
    }
    private static bool Finite(Point p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
    private static RouteEstimate Failed(string reason) => new(false, reason, [], 0, 0, []);

    private static RouteEstimate Estimate(Point[] points, double seconds, string limitation)
    {
        double length = 0;
        var uncertain = new List<RouteUncertainty>();
        for (int i = 1; i < points.Length; i++)
        {
            length += points[i - 1].DistanceTo(points[i]);
            uncertain.Add(new(points[i - 1], points[i], limitation));
        }
        return new(true, null, points, length, seconds, [.. uncertain]);
    }

    private static RouteEstimate GroundRoute(Terrain ground, DriveProfile drive, Point from, Point to)
    {
        const string limitation = "Оценка по известной географии и начальной конфигурации. Живые препятствия, текущая нагрузка, энергия и повороты требуют проверки при исполнении.";
        if (!Stand(from) || !Stand(to)) return Failed("Начало или конец не проходит по известным препятствиям и габариту сборки.");
        if (from == to) return Estimate([from], 0, limitation);
        if (SegmentSeconds(from, to) is { } direct) return Estimate([from, to], direct, limitation);

        // Prepared mesh plus surface centre lines preserves narrow known fords
        // and crossings; from/to axes connect arbitrary metric destinations.
        double[] xs = Axis(ground.Width, from.X, to.X, ground.Surfaces.Select(s => s.X + s.Width / 2));
        double[] ys = Axis(ground.Height, from.Y, to.Y, ground.Surfaces.Select(s => s.Y + s.Height / 2));
        int width = xs.Length, count = width * ys.Length;
        int start = Array.IndexOf(ys, from.Y) * width + Array.IndexOf(xs, from.X);
        int goal = Array.IndexOf(ys, to.Y) * width + Array.IndexOf(xs, to.X);
        var distance = Enumerable.Repeat(double.PositiveInfinity, count).ToArray();
        var previous = Enumerable.Repeat(-1, count).ToArray();
        var open = new PriorityQueue<int, (double Cost, int Node)>();
        distance[start] = 0;
        open.Enqueue(start, (from.DistanceTo(to) / drive.SpeedMps, start));
        var closed = new bool[count];
        while (open.TryDequeue(out int current, out _))
        {
            if (closed[current]) continue;
            if (current == goal)
            {
                var path = new List<Point>();
                for (int node = goal; node >= 0; node = previous[node]) path.Add(At(node));
                path.Reverse();
                // Keep only useful turns. Each shortcut is checked against the
                // same known terrain; a road crossing cannot disappear here.
                var compact = new List<Point> { path[0] };
                double seconds = 0;
                for (int first = 0; first < path.Count - 1;)
                {
                    int next = path.Count - 1;
                    double? cost;
                    while ((cost = SegmentSeconds(path[first], path[next])) == null) next--;
                    seconds += cost.Value;
                    compact.Add(path[next]);
                    first = next;
                }
                return Estimate([.. compact], seconds, limitation);
            }
            closed[current] = true;
            int x = current % width, y = current / width;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if (dx == 0 && dy == 0 || nx < 0 || ny < 0 || nx >= width || ny >= ys.Length) continue;
                int next = ny * width + nx;
                if (closed[next] || SegmentSeconds(At(current), At(next)) is not { } cost) continue;
                double score = distance[current] + cost;
                if (score >= distance[next]) continue;
                distance[next] = score;
                previous[next] = current;
                open.Enqueue(next, (score + At(next).DistanceTo(to) / drive.SpeedMps, next));
            }
        }
        return Failed("По известной карте не найден проход с данным габаритом и уклонами. Уточните промежуточные точки; это не доказательство отсутствия любого пути.");

        Point At(int node) => new(xs[node % width], ys[node / width]);
        bool Stand(Point point) => ground.CanStand(point, drive.RadiusM) && ground.HasSupport(point) &&
            ground.SurfaceAt(point) != SurfaceKind.Water && (ground.SurfaceAt(point) != SurfaceKind.Rough || drive.RoughSpeedFactor > 0);

        double? SegmentSeconds(Point a, Point b)
        {
            if (!Stand(a) || !Stand(b)) return null;
            double length = a.DistanceTo(b);
            if (length == 0) return 0;
            foreach (var obstacle in ground.Obstacles)
            {
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double t = Math.Clamp(((obstacle.Center.X - a.X) * dx + (obstacle.Center.Y - a.Y) * dy) / (length * length), 0, 1);
                if (obstacle.Center.DistanceTo(new(a.X + t * dx, a.Y + t * dy)) < obstacle.Radius + drive.RadiusM - 1e-9) return null;
            }
            var ray = new Path2(a, new(b.X - a.X, b.Y - a.Y), default, 0);
            var cuts = ground.SurfaceCuts(ray);
            cuts.Add(0);
            cuts.Add(1);
            cuts.Sort();
            double seconds = 0;
            for (int i = 1; i < cuts.Count; i++)
            {
                double span = cuts[i] - cuts[i - 1];
                if (span <= 0) continue;
                var mid = ray.At((cuts[i] + cuts[i - 1]) / 2);
                if (!ground.HasSupport(mid)) return null;
                var surface = ground.SurfaceAt(mid);
                if (surface == SurfaceKind.Water || surface == SurfaceKind.Rough && drive.RoughSpeedFactor == 0) return null;
                var slope = ground.SlopeAt(mid);
                double along = (slope.X * (b.X - a.X) + slope.Y * (b.Y - a.Y)) / length;
                double across = (slope.Y * (b.X - a.X) - slope.X * (b.Y - a.Y)) / length;
                if (Math.Abs(along) > drive.MaxGrade + 1e-10 || Math.Abs(across) > drive.MaxCrossGrade + 1e-10) return null;
                double speed = drive.SpeedMps * (surface == SurfaceKind.Rough ? drive.RoughSpeedFactor : 1);
                seconds += length * span * Math.Sqrt(1 + along * along) / speed;
            }
            return seconds;
        }
    }

    private static double[] Axis(double limit, double from, double to, IEnumerable<double> centers) =>
        Enumerable.Range(0, (int)(limit / Terrain.Grid) + 1).Select(n => (double)n * Terrain.Grid)
            .Concat(centers).Append(from).Append(to).Where(p => p >= 0 && p <= limit).Distinct().Order().ToArray();
}

public sealed partial class Episode
{
    private ImmutableArray<TravelProfile> KnownTravel(string actor)
    {
        var owner = Actor(actor);
        var known = KnowledgeOf(actor).View(NowUs);
        var permitted = known.Feeds.Select(f => f.Source).Append(owner.Vehicle)
            .Concat(controls.KnownPermissions(actor).Where(p => p.Allowed && p.Key.Kind is PermissionKind.Candidate or PermissionKind.ManageFunction)
                .Select(p => p.Key.Endpoint)).ToHashSet(StringComparer.Ordinal);
        if (Scenario.CommandModel && commandKnownVehicles.TryGetValue(actor, out var affiliations))
            permitted.UnionWith(affiliations.Keys);
        var stored = Scenario.Stock.Where(s => s.Kind == StockKind.Equipment).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var starts = Scenario.Vehicles.ToDictionary(v => v.Vehicle, v => v.Start.Position, StringComparer.Ordinal);
        return [.. roster.Where(u => u.Side == owner.Side && permitted.Contains(u.Vehicle)).Select(u =>
            new TravelProfile(u.Vehicle, u.Build.Drive, u.Build.Flight, u.Build.Design.Owner(FunctionKind.Drive) != null)
            {
                InitiallyDeployed = !stored.Contains(u.Vehicle),
                InitialPosition = stored.Contains(u.Vehicle) ? null : starts[u.Vehicle]
            })];
    }
}
