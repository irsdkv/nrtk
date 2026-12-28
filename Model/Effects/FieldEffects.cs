namespace Nrtk;

public enum SiteKind { Barrier, Rubble, Net, Mine, Trap, Tripwire }
public sealed record FieldSite(string Id, SiteKind Kind, Obstacle Body, ImpactProfile? Hazard = null);
public sealed record FieldWork(string Site, string Vehicle, long CommandId, long DueUs,
    string? Part = null, string? Load = null);
public sealed record FieldState(string[] Removed, FieldWork[] Work, ActiveZone[] Zones);

public sealed record VisibilityZone(long DurationUs, double Light, double Visibility)
{
    internal void Validate()
    {
        if (DurationUs <= 0 || Light is not (>= 0 and <= 1) || Visibility is not (>= 0 and <= 1)
            || Light == 0 && Visibility == 1)
            throw new ArgumentException("Проверьте срок, освещение и пропускание временной зоны.");
    }
}

public sealed record ActiveZone(Point Center, double Z, double RadiusM, long UntilUs, VisibilityZone Profile,
    string Vehicle, long CommandId)
{
    public bool Covers(Point p, double z) => double.Hypot(p.DistanceTo(Center), z - Z) <= RadiusM;
}

public sealed partial record Scenario
{
    public FieldSite[] Sites { get; init; } = [];
}

public sealed partial record ActorProfile
{
    public Transform3? FieldTarget { get; init; }
}

public sealed class FieldEffects
{
    private readonly Terrain terrain;
    private readonly List<FieldSite> sites = [];
    private readonly List<Obstacle> obstacles = [];
    private readonly List<ActiveZone> zones = [];
    private readonly List<string> removed = [];
    internal readonly List<FieldWork> Work = [];

    public IReadOnlyList<FieldSite> ActiveSites => sites;
    public IReadOnlyList<Obstacle> Obstacles => obstacles;
    public IReadOnlyList<ActiveZone> Zones => zones;

    public FieldEffects(FieldSite[] initial, Terrain terrain, long durationUs)
    {
        this.terrain = terrain;
        var ids = new HashSet<string>();
        foreach (var site in initial)
        {
            if (site == null || string.IsNullOrWhiteSpace(site.Id) || !ids.Add(site.Id) || !Enum.IsDefined(site.Kind))
                throw new ArgumentException("Укажите тип и уникальное имя участка.");
            var body = site.Body;
            if (!terrain.Contains(body.Center) || body.Radius <= 0 || !double.IsFinite(body.Radius)
                || body.Height <= 0 || !double.IsFinite(body.Bottom(terrain) + body.Height))
                throw new ArgumentException($"Проверьте геометрию участка «{site.Id}».");
            bool trap = site.Kind is SiteKind.Mine or SiteKind.Trap or SiteKind.Tripwire;
            if (trap != (site.Hazard != null))
                throw new ArgumentException($"Проверьте профиль опасности «{site.Id}».");
            if (site.Hazard is { } hazard)
            {
                hazard.Validate();
                if (hazard.Zone != null || hazard.WorkReachM > 0 || hazard.RadiusM > 0 ||
                    hazard.OutageUs > long.MaxValue - durationUs)
                    throw new ArgumentException("Опасность действует на вошедшую в участок платформу.");
            }
            else obstacles.Add(body);
            sites.Add(site);
        }
    }

    public long NextUs
    {
        get
        {
            long next = long.MaxValue;
            foreach (var zone in zones) next = Math.Min(next, zone.UntilUs);
            foreach (var work in Work) next = Math.Min(next, work.DueUs);
            return next;
        }
    }

    public static Decision? Decide(ActorProfile profile, ActorView view)
    {
        if (profile.FieldTarget is not { } at) return null;
        if (!profile.CanUsePayload || view.Self is not { Payload: true, Charges: > 0 })
            return new(null, "Нет права, ресурса или доступной нагрузки для обработки точки");
        return new(new Request(FunctionKind.Payload, new(at.X, at.Y)) { TargetZ = at.Z }, "Работа в заданной точке");
    }

    internal void Remove(FieldSite site)
    {
        sites.Remove(site);
        if (site.Hazard == null) obstacles.Remove(site.Body);
        removed.Add(site.Id);
    }

    internal FieldSite? WorkSite(Command command, Point origin, double z, double reach)
    {
        foreach (var site in sites)
        {
            var body = site.Body;
            double bottom = body.Bottom(terrain);
            if (command.Target.DistanceTo(body.Center) <= body.Radius &&
                (command.TargetZ is not double targetZ || targetZ >= bottom && targetZ <= bottom + body.Height) &&
                InReach(site, origin, z, reach) && !Work.Any(w => w.Site == site.Id))
                return site;
        }
        return null;
    }

    internal bool InReach(FieldSite site, Point origin, double z, double reach)
    {
        double bottom = site.Body.Bottom(terrain);
        double distance = Math.Max(0, origin.DistanceTo(site.Body.Center) - site.Body.Radius);
        return double.Hypot(distance, z - Math.Clamp(z, bottom, bottom + site.Body.Height)) <= reach;
    }

    internal void AddZone(ActiveZone zone) => zones.Add(zone);

    public double Light(Point at, double z, long nowUs, double ambient)
    {
        foreach (var zone in zones)
            if (nowUs < zone.UntilUs && zone.Covers(at, z)) ambient = Math.Max(ambient, zone.Profile.Light);
        return ambient;
    }

    // Project the center onto the finite sight line. Each crossed sphere
    // attenuates the visual signal once, even with both ends inside.
    public double Visibility(Point from, double fromZ, Point to, double toZ, long nowUs)
    {
        double transmission = 1;
        foreach (var zone in zones)
        {
            if (zone.UntilUs <= nowUs || zone.Profile.Visibility == 1) continue;
            double x = to.X - from.X, y = to.Y - from.Y, z = toZ - fromZ;
            double norm = x * x + y * y + z * z;
            double dot = (zone.Center.X - from.X) * x + (zone.Center.Y - from.Y) * y + (zone.Z - fromZ) * z;
            double t = norm == 0 ? 0 : Math.Clamp(dot / norm, 0, 1);
            if (zone.Covers(new(from.X + x * t, from.Y + y * t), fromZ + z * t))
                transmission *= zone.Profile.Visibility;
        }
        return transmission;
    }

    public void Expire(long nowUs, Journal journal)
    {
        for (int i = zones.Count - 1; i >= 0; i--)
        {
            var zone = zones[i];
            if (zone.UntilUs > nowUs) continue;
            zones.RemoveAt(i);
            journal.Add(nowUs, "zone.end", zone.Vehicle, "Временное изменение видимости окончено", zone.CommandId);
        }
    }

    public FieldState Capture() => new([.. removed], [.. Work], [.. zones]);

    public void Restore(FieldState state, long nowUs)
    {
        foreach (var id in state.Removed)
            Remove(sites.SingleOrDefault(s => s.Id == id) ?? throw new InvalidDataException("Неизвестный участок."));
        foreach (var zone in state.Zones)
        {
            zone.Profile.Validate();
            if (zone.UntilUs <= nowUs || zone.UntilUs - nowUs > zone.Profile.DurationUs ||
                !terrain.Contains(zone.Center) || !double.IsFinite(zone.Z) ||
                !double.IsFinite(zone.RadiusM) || zone.RadiusM <= 0)
                throw new InvalidDataException("Повреждена временная зона.");
            zones.Add(zone);
        }
        foreach (var work in state.Work)
        {
            if (work.DueUs <= nowUs || !sites.Any(s => s.Id == work.Site) ||
                Work.Any(w => w.Site == work.Site || w.Vehicle == work.Vehicle && w.Part == work.Part))
                throw new InvalidDataException("Неверное состояние инженерных работ.");
            Work.Add(work);
        }
    }
}
