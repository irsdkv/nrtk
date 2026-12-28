namespace Nrtk;

// A support role in the pass encounter. The two original vehicles keep the objective.
public sealed record FieldTrial(Scenario Plan, string Brief)
{
    public const string Support = "Поддержка", Vehicle = "Напарник";

    public static FieldTrial Prepare(Scenario pass, Catalog ready, Build build, string side)
    {
        if (!ready.Builds.Any(b => ReferenceEquals(b, build)))
            throw new InvalidDataException("Для пробы выберите сохранённую версию в каталоге.");
        var ally = pass.Actors.Single(a => a.Side == side);
        var rival = pass.Actors.Single(a => a.Side != side);
        bool north = ally.Side == pass.Goals[0].Side;
        Point At(double x, double y) => north ? new(x, y) : new(160 - x, 160 - y);
        bool Mounted(Part p) => build.Design.Installed(p.Id);
        var load = build.PayloadOptions().FirstOrDefault(p => build.Design.Installed(p.Part));
        bool work = load?.Effect.Impact.WorkReachM > 0;
        bool mobile = build.Design.Owner(FunctionKind.Drive) is { } drive && Mounted(drive);
        bool jammer = build.Design.Parts.Any(p => p.Profile.Suppression != null && Mounted(p));
        bool camera = build.Design.Providers(FunctionKind.Camera).Any(p => build.Design.SensorPosition(p.Id));
        bool radio = build.RemoteNodes == null && build.Design.Owner(FunctionKind.Radio) is { } aerial && Mounted(aerial);
        bool relay = build.RemoteNodes?.Selected != null || radio && (build.Appearance?.Kit is KitKind.Relay or KitKind.Carrier ||
            !mobile && !jammer && !camera && load == null);
        bool cargo = build.Design.Parts.Any(p => p.Profile.Kind == PartKind.Cargo && p.Parent != null);
        FlightOrder? flight = null;
        if (build.Flight is { } air)
        {
            if (!mobile) throw new InvalidDataException("Проверьте привод аппарата в конструкторе.");
            if (build.Launch?.Vertical == true)
                flight = new(AirMode.Hover, Math.Min(5, air.Hover!.Fast.Speed.Full), 1, LaunchAction.Vertical);
            else if (build.Launch?.Runway != null)
                flight = new(AirMode.Wing, air.Wing!.Reference.Speed.Full, 1, LaunchAction.Runway);
            else throw new InvalidDataException("Для старта нужен носитель. Назначьте его в подготовке боя.");
        }
        bool runway = flight?.Launch == LaunchAction.Runway;
        var start = work ? At(41, 86.5) : runway ? At(14, 72) : jammer ? At(99, 89) :
            mobile ? At(38, 90) : At(56, 89);
        var destination = work || !mobile ? start : runway ? At(143, 72) : At(74, 90);
        var pose = new Pose(start, (north ? 0 : Math.PI) - (work ? Math.PI / 2 : 0));
        var placement = new Placement(Vehicle, build.Id, build.Version, pose) { Side = side };
        var site = At(41, 82);
        var helper = new ActorProfile(side, Support, Vehicle, destination, mobile && !work,
            load != null, ally.MaxAgeUs, true)
        {
            Feeds = [new(Vehicle, Live: camera)], CanManageNodes = build.RemoteNodes != null,
            Flight = flight, CruiseAltitudeM = Math.Min(5, build.Flight?.CeilingM ?? 5),
            FieldTarget = work ? new(site.X, site.Y, new Terrain(pass.Map).HeightAt(site) + 1) : null
        };
        if (radio) ally = ally with { Feeds = [.. ally.Feeds, new(Vehicle, Live: camera)] };
        var plan = pass with
        {
            PlayerSide = side, Actors = [ally, helper, rival], Vehicles = [placement, .. pass.Vehicles],
            Goals = [.. pass.Goals.Select(g => g with { Vehicles = [pass.Actors.Single(a => a.Side == g.Side).Vehicle] })],
            Sites = work ? [new("Завал на пути", SiteKind.Rubble, new(site, .75, 2))] : []
        };

        string task = work ? $"Расчистите завал на пути «{ally.Vehicle}». Работа начнётся автоматически. Через 30 с проверьте проход. При срыве повторите «Работай {site.X} {site.Y} 1»." :
            jammer ? "Подавитель работает автоматически. Проследите за задержками и потерями связи у зоны. Помехи затрагивают и своих." :
            relay ? $"Команды и телеметрия «{ally.Vehicle}» идут через вашу технику. Следите за свежестью данных у «{ally.Actor}»." :
            cargo && mobile ? $"Доставьте груз к точке {destination.X} {destination.Y}. Следите за скоростью и запасом энергии." :
            load != null ? "Поддержите союзника. Следите за свежими отметками и расходом зарядов." :
            camera ? "Наблюдайте за подходом к зоне. Отметка может показать только направление, без точных координат." :
            "Проверьте питание и доступность оборудования в телеметрии.";
        if (flight != null) task = (runway ? "Старт с разбега. " : "Вертикальный взлёт. ") + task;
        if (helper.CanDrive) task += $" Маршрут задан. Чтобы изменить его, введите «К точке {destination.X} {destination.Y + 2}».";
        if (build.Appearance?.Kit == KitKind.Carrier) task += " В этой пробе носитель без второго аппарата.";
        if (radio && camera) task += $" Поток наблюдений получает «{ally.Actor}».";
        return new(Network(plan, ready, build, relay), task);
    }

    private static Scenario Network(Scenario plan, Catalog ready, Build build, bool relay)
    {
        var terrain = new Terrain(plan.Map);
        var roster = plan.Vehicles.Select(v => new BattleUnit(plan.SideOf(v.Vehicle), v,
            ready.Builds.Single(b => b.Id == v.BuildId && b.Version == v.Version), terrain)).ToArray();
        var nodes = Terminals.Defaults(roster, plan.Actors);
        var ally = plan.Actors[0];
        var rival = plan.Actors[2];
        var links = new List<TransportLink>();
        void Link(string from, string to)
        {
            string id = $"{from} → {to}";
            links.Add(new(id, from, to, [id], 2048, 150_000));
        }
        void Pair(string first, string second) { Link(first, second); Link(second, first); }
        Pair(rival.Actor, rival.Vehicle);
        if (relay)
        {
            string bridge = build.RemoteNodes?.Selected is { } part ? $"{Vehicle}/{part}" : Vehicle;
            nodes = [.. nodes.Select(t => t.Id == bridge ? t with { Relay = true } : t)];
            Pair(ally.Actor, bridge);
            Pair(bridge, ally.Vehicle);
        }
        else
        {
            Pair(ally.Actor, ally.Vehicle);
            if (ally.Feeds.Any(f => f.Source == Vehicle)) Link(Vehicle, ally.Actor);
        }
        return plan with { Terminals = nodes, Links = [.. links], Resources = [.. links.Select(l => new TransportResource(l.Id, l.BytesPerSecond))] };
    }
}
