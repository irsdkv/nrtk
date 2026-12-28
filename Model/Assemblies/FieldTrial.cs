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
        var loads = build.PayloadOptions();
        var load = loads.FirstOrDefault(p => build.Design.Installed(p.Part));
        string? PayloadName(PayloadProfile item) => ReferenceProgram.PayloadName(item.Part, item.Effect.Load.Name,
            item.Effect.Delivery.Mode, !loads.Any(p => p.Part == item.Part &&
                p.Effect.Delivery.Mode == item.Effect.Delivery.Mode && p != item));
        bool work = load?.Effect.Impact.WorkReachM > 0;
        bool mobile = build.Design.Owner(FunctionKind.Drive) is { } drive && Mounted(drive);
        var suppressors = build.Design.Parts.Where(p => p.Profile.Suppression != null && Mounted(p));
        bool jammer = suppressors.Any();
        bool camera = build.Design.Providers(FunctionKind.Camera).Any(p => build.Design.SensorPosition(p.Id));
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
        var terrain = new Terrain(pass.Map);
        BattleUnit Place(string owner, Placement v) => new(owner, v,
            ready.Builds.Single(b => b.Id == v.BuildId && b.Version == v.Version), terrain);
        var unit = Place(side, placement);
        var (command, reading, radioProblem) = build.RemoteNodes == null &&
            build.Design.Owner(FunctionKind.Radio) is { } aerial && Mounted(aerial) ? unit.RadioRates() : default;
        // The original edition suggests the trial role, even for a renamed copy without a skin.
        bool relayTrial = build.Origin is { } origin && FieldCatalog.All.Any(p =>
            p.SourceId == origin.SourceId && p.Version == origin.Version && p.Variant == origin.Variant &&
            p.Kit is KitKind.Relay or KitKind.Carrier);
        bool relay = command > 0 && reading > 0 && (relayTrial ||
            !mobile && !jammer && !camera && load == null);
        if (build.RemoteNodes?.Selected is { } selected)
        {
            // This bridge forwards over the air. Its local data cable may be one-way.
            using var journal = new Journal();
            var nodes = Terminals.Defaults([unit], []);
            var preview = new Terminals(nodes, [unit], terrain, journal, _ => []);
            string id = nodes.Single(n => n.Part == selected).Id;
            relay = preview.Start(id);
            if (relay) preview.Stop(id);
            else radioProblem = preview.State(id) == TerminalState.Ready
                ? "Не хватает мощности передатчику" : "Выносной узел недоступен";
        }
        var site = At(41, 82);
        var helper = new ActorProfile(side, Support, Vehicle, destination, mobile && !work,
            load != null, ally.MaxAgeUs, true)
        {
            Feeds = [new(Vehicle, Live: camera)], CanManageNodes = build.RemoteNodes != null,
            Flight = flight, CruiseAltitudeM = Math.Min(5, build.Flight?.CeilingM ?? 5),
            FieldTarget = work ? new(site.X, site.Y, terrain.HeightAt(site) + 1) : null
        };
        if (reading > 0) ally = ally with { Feeds = [.. ally.Feeds, new(Vehicle, Live: camera)] };
        // InitialInfo is visible in the role's own briefing and survives a save.
        // A task or a directive would also feed the command interpreter.
        string purpose, action, lead;
        if (helper.FieldTarget is { } target)
        {
            purpose = $"Расчистите проезд для машины «{ally.Vehicle}».";
            string duration = loads is [var tool] ? $" ({tool.Effect.Delivery.DelayUs / 1e6:0.######} с)" : "";
            action = "Если задана точка нагрузки, программа может сама запросить расчистку. " +
                "Откройте «Детали» и проверьте время снимка, ответ, состояние инструмента и заряды. " +
                "«Обработка начата» подтверждает только старт. " +
                $"Повтор «Работай {target.X} {target.Y} {target.Z:0.#}» возможен, если инструмент исправен, свободен и достаёт до завала. " +
                $"Нужны ещё один заряд и время на полный цикл{duration}.";
            lead = $"На пути завал. Машине «{Vehicle}» поручено расчистить проезд. Следите за движением своей машины.";
        }
        else if (jammer)
        {
            var power = unit.Allocate();
            if (suppressors.Any(p => power.HasPower(p.Id)))
            {
                purpose = "Создавайте помехи у зоны. Подавитель работает автоматически.";
                action = "Следите за питанием модуля. Помехи могут затронуть и свою сторону.";
                lead = $"Рядом с зоной работает подавитель. Следите за временем получения данных машины «{ally.Vehicle}».";
            }
            else
            {
                purpose = "На старте подавитель без питания и не создаёт помех.";
                action = "В конструкторе проверьте подключение модуля и доступную мощность источника.";
                lead = $"У машины «{Vehicle}» подавитель без питания. Не рассчитывайте на помехи на старте.";
            }
        }
        else if (relay)
        {
            purpose = $"Поддерживайте связь с машиной «{ally.Vehicle}».";
            action = $"Для команд и телеметрии выбран маршрут через ретранслятор. Получатель данных — оператор «{ally.Actor}».";
            lead = $"Для связи с машиной «{ally.Vehicle}» назначен ретранслятор «{Vehicle}». Сверяйте время замера и получения.";
        }
        else if (load is { Charges: > 0, Effect.Delivery.Mode: DeliveryMode.Drop })
        {
            bool area = load.Effect is { Delivery.HitChance: > 0, Impact: { RadiusM: > 0, Zone: null } };
            purpose = $"Проверьте сброс у точки ({destination.X}, {destination.Y}). " +
                (area ? "При приземлении груз может задеть и свою машину." : "Груз действует при приземлении.");
            action = PayloadName(load) is { } name
                ? "Без заданной точки нагрузки давайте отдельное указание на каждый сброс. " +
                    $"После остановки или зависания — «Сбрось {name}»."
                : "Имя устройства или нагрузки не подходит для команды.";
            lead = $"Сбросом груза машины «{Vehicle}» управляет оператор «{Support}».";
        }
        else if (load is { Charges: > 0, Effect.Delivery.Mode: DeliveryMode.SingleUse })
        {
            purpose = "Проверьте одноразовое применение. Машину нельзя будет восстановить.";
            action = PayloadName(load) is { } name
                ? $"Для ручного применения укажите «Примени {name} / X Y Z». " +
                    $"Замените X, Y, Z координатами точки в пределах {load.Effect.Delivery.ReachM} м от устройства."
                : "Имя устройства или нагрузки не подходит для команды.";
            lead = $"Машина «{Vehicle}» рассчитана на одно применение.";
        }
        else if (cargo && mobile)
        {
            purpose = $"Доставьте груз к точке ({destination.X}, {destination.Y}).";
            action = "Следите за скоростью и запасом энергии с грузом.";
            lead = $"Задача машины «{Vehicle}» — доставить груз. Оставьте ей место на подходе к зоне.";
        }
        else if (load != null)
        {
            purpose = $"Прикройте машину «{ally.Vehicle}» на подходе к зоне.";
            action = "Следите за свежими отметками и расходом зарядов.";
            lead = $"Задача машины «{Vehicle}» — прикрыть подход. Сохраните заряд собственной нагрузки к концу боя.";
        }
        else if (camera)
        {
            purpose = "Наблюдайте за подходом к зоне." + (reading > 0 ? $" Получатель наблюдений — оператор «{ally.Actor}»." : "");
            action = "Проверяйте время отметки.";
            var channels = build.Sensors.Where(s => build.SensorPart(s) is { } id && build.Design.SensorPosition(id)).ToArray();
            if (channels.Length > 0)
            {
                if (channels.All(s => s.Channel == SensorChannel.Radio && s.RadioFix == RadioFix.None))
                    action += " Радиоприёмник не определяет ни направление, ни координаты.";
                else if (channels.All(s => s.RadioFix != RadioFix.None && (s.BearingOnly || s.RadioFix == RadioFix.Bearing)))
                    action += " Иногда известно только направление, без точных координат.";
            }
            lead = $"Задача машины «{Vehicle}» — наблюдать за подходом к зоне.";
        }
        else
        {
            purpose = "Проверьте работу оборудования по телеметрии.";
            action = "Следите за питанием и доступностью устройств.";
            lead = $"За оборудование машины «{Vehicle}» отвечает оператор «{Support}».";
        }
        if (flight != null) action = (runway ? "Старт с разбега. " : "Вертикальный взлёт. ") + action;
        if (helper.CanDrive)
        {
            if (!cargo) action += $" Маршрут к точке ({destination.X}, {destination.Y}).";
            action += $" Чтобы изменить маршрут, введите «К точке {destination.X} {destination.Y + 2}».";
        }
        if (build.Design.AirMounts(Vehicle).Any(m => unit.CradleReady(m.Cradle!)))
            action += " В этой пробе носитель без второго аппарата.";
        if (radioProblem != null)
        {
            action += $" Радиостанция на старте · {radioProblem}. Оператор «{ally.Actor}» связывается с машиной «{ally.Vehicle}» напрямую.";
            lead += $" Радиостанция напарника на старте · {radioProblem}. Связь с вашей машиной прямая.";
        }
        if (reading > 0 && camera && !relay) lead += " Если поступят наблюдения, проверьте время получения.";
        ally = ally with { InitialInfo = $"Машина «{Vehicle}» · роль «{Support}».\n{lead}" };
        helper = helper with { InitialInfo = $"{purpose}\n{action}" };

        var plan = pass with
        {
            PlayerSide = side, Actors = [ally, helper, rival], Vehicles = [placement, .. pass.Vehicles],
            Goals = [.. pass.Goals.Select(g => g with { Vehicles = [pass.Actors.Single(a => a.Side == g.Side).Vehicle] })],
            Sites = work ? [new("Завал на пути", SiteKind.Rubble, new(site, .75, 2))] : []
        };

        BattleUnit[] roster = [unit, .. pass.Vehicles.Select(v => Place(plan.SideOf(v.Vehicle), v))];
        return new(Network(plan, roster, build, relay), helper.InitialInfo);
    }

    private static Scenario Network(Scenario plan, BattleUnit[] roster, Build build, bool relay)
    {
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
