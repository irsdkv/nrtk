namespace Nrtk;

public static partial class CompetitiveMatches
{
    public const string EliminationTitle = "Заречье · уничтожение и выживание";

    public static Scenario Elimination(Scenario pass, Catalog catalog, string? playerSide)
    {
        var seed = pass with
        {
            Map = "district-1", PlayerSide = playerSide, DurationUs = 2_700_000_000,
            EndWhen = "Север", Contest = new(BattleKind.Elimination),
            Goals = [new("Север", new(1000, 1000), 40, FunctionKind.Drive),
                new("Юг", new(1000, 1000), 40, FunctionKind.Drive)]
        };
        Point[][] loops =
        [
            [new(400, 1000), new(800, 1000), new(800, 600), new(1600, 600), new(1600, 1000),
                new(1600, 1400), new(800, 1400), new(800, 1000), new(400, 1000)],
            [new(400, 1000), new(400, 600), new(1200, 600), new(1200, 1000), new(1200, 1400),
                new(400, 1400), new(400, 1000)],
            [new(800, 1000), new(800, 1400), new(1600, 1400), new(1600, 1000), new(1600, 600),
                new(800, 600), new(800, 1000)],
            [new(400, 1400), new(400, 600), new(1600, 600), new(1600, 1400), new(800, 1400),
                new(800, 1000), new(400, 1000), new(400, 1400)]
        ];
        // Expand authored street circuits into separate directional lanes and explicit corner turns.
        Point[] StreetCircuit(Point[] circuit, double lane, int entry = 0)
        {
            var ring = circuit[..^1];
            List<Point> route = [];
            for (int step = 0; step < ring.Length; step++)
            {
                int i = (entry + step) % ring.Length;
                var p = ring[i];
                Point Normal(Point from, Point to)
                {
                    double length = from.DistanceTo(to);
                    return new(-(to.Y - from.Y) / length, (to.X - from.X) / length);
                }
                var incoming = Normal(ring[(i + ring.Length - 1) % ring.Length], p);
                var outgoing = Normal(p, ring[(i + 1) % ring.Length]);
                double denominator = 1 + incoming.X * outgoing.X + incoming.Y * outgoing.Y;
                Point Offset(Point direction) => new(p.X + lane * direction.X, p.Y + lane * direction.Y);
                if (denominator < .5)
                {
                    route.Add(Offset(incoming));
                    route.Add(Offset(outgoing));
                }
                else route.Add(Offset(new((incoming.X + outgoing.X) / denominator,
                    (incoming.Y + outgoing.Y) / denominator)));
            }
            return [.. route, route[0]];
        }
        List<PreparedMachine> machines = [];
        void Add(string side, string actor, string vehicle, string equipment, Point start, Point sector,
            string charter, string division, string description, bool scoring = false,
            Point[]? route = null, bool observer = false)
        {
            string lead = side == "Север" ? "Альфа" : "Бета";
            var build = catalog.Builds.First(b => b.Origin?.Name == equipment && b.Version == 1);
            var profile = new ActorProfile(side, actor, vehicle, sector,
                build.Design.Providers(FunctionKind.Drive).Any(), !observer && build.Assembly.Charges > 0,
                20_000_000, actor != lead)
            {
                Role = observer ? ActorRole.Observer : actor == lead ? ActorRole.Operator : ActorRole.Onboard,
                Superior = actor == lead ? null : lead, ReceivePublicObjective = true,
                Charter = charter + (route == null ? "" : "; " + ReferenceProgram.WaypointCharter(route, repeat: true)),
                Division = division,
                Flight = build.Flight == null ? null : new(AirMode.Hover, 6, 2, LaunchAction.Vertical),
                CruiseAltitudeM = 36,
                InitialInfo = "Исходные вводные подготовки. " + description +
                    " При смене пути укажите повороты по улицам. Указание игрока меняет действие; после его снятия действует исходное поручение."
            };
            machines.Add(new(profile, build, new(start, side == "Север" ? 0 : Math.PI), scoring));
        }
        void Hunter(string side, string actor, string vehicle, string equipment, Point start, int loop, double lane, int entry = 0)
        {
            var points = StreetCircuit(loops[loop], lane, entry);
            string lead = side == "Север" ? "Альфа" : "Бета";
            Add(side, actor, vehicle, equipment, start, points[^1],
                actor == lead ? "Ищи противника" : "Ищи противника; Доложи " + lead,
                side == "Север" ? "Поиск" : "Прикрытие", "Машина проверяет свой уличный маршрут. Свежий доклад даёт место для проверки, но воздействие требует собственного наблюдения и расходует конечные заряды.",
                side == "Север", points[..^1]);
        }

        Hunter("Север", "Альфа", "Атлас", "Оникс Двойка", new(200, 1000), 0, 4);
        var first = StreetCircuit([new(1600, 1400), new(1600, 1000), new(1600, 600),
            new(800, 600), new(800, 1000), new(800, 1400), new(1600, 1400)], 12);
        var second = StreetCircuit([new(1200, 1000), new(1200, 600), new(400, 600),
            new(400, 1000), new(400, 1400), new(1200, 1400), new(1200, 1000)], 12);
        Add("Юг", "Бета", "Парус", "Гейзер Обзор", first[0], first[^1],
            "Сохраняй машину; Доложи Контур", "Сохраняемая машина", "Защищаемый гусеничный разведчик идёт по восточному уличному кольцу. Его собственные наблюдения поступают вооружённому прикрытию; чужая отметка не перенаправляет сохранение автоматически.", true, first[..^1]);
        Add("Юг", "Скол", "Караван", "Ручей Борт", second[0], second[^1],
            "Сохраняй машину; Доложи Шквал", "Сохраняемая машина", "Вторая защищаемая платформа проходит западное кольцо. Она отличается от разведчика ходовой частью, обзором и запасом энергии; можно разнести маршруты или сблизить прикрытие.", true,
            second[..^1]);

        Hunter("Север", "Вектор", "Кедр", "Пласт Луч", new(240, 996), 0, 8);
        Hunter("Север", "Линия", "Липа", "Кремень Щит", new(280, 1004), 1, 12);
        Hunter("Север", "Поток", "Ручей", "Флюорит", new(220, 1400), 3, 4);
        Hunter("Север", "Гроза", "Гром", "Морена Всплеск", new(260, 1396), 2, 8, 1);
        Hunter("Север", "Волна", "Прибой", "Кварц Свод", new(300, 1404), 3, 12);
        Hunter("Север", "Опора", "Камень", "Кварц Клин", new(340, 1000), 2, 16);
        Hunter("Север", "Звено", "Струя", "Пласт Жар", new(200, 980), 1, 16);
        Hunter("Север", "Факел", "Кромка", "Гнейс", new(340, 1400), 3, 8);
        Hunter("Юг", "Контур", "Иней", "Оникс Двойка", new(1700, 1000), 2, 16, 3);
        Hunter("Юг", "Грань", "Клён", "Пласт Луч", new(1720, 1016), 0, 8, 4);
        Hunter("Юг", "Рубеж", "Откос", "Кремень Щит", new(1680, 984), 1, 16, 3);
        Hunter("Юг", "Шквал", "Ветер", "Морена Всплеск", new(1740, 1400), 3, 16, 3);
        Hunter("Юг", "Порыв", "Вихрь", "Кварц Свод", new(1700, 1384), 2, 8, 2);
        Hunter("Юг", "Связка", "Пламя", "Флюорит", new(1780, 1416), 0, 16, 5);
        Hunter("Юг", "Заслон", "Утёс", "Гнейс", new(1800, 1000), 1, 8, 3);

        var redScout = StreetCircuit(loops[0], 12);
        Add("Север", "Поддержка", "Искра", "Гейзер Дозор", new(180, 1020), redScout[^1],
            "Ищи противника; Доложи Альфа", "Разведка", "Быстрый разведчик проверяет улицы раньше тяжёлой группы. Получателя доклада можно сменить на свежего участника поиска.", route: redScout[..^1]);
        var blueScout = StreetCircuit(loops[2], 12, 3);
        Add("Юг", "Обзор", "Зарница", "Кремень Вышка", new(1640, 1000), blueScout[^1],
            "Ищи противника; Доложи Контур", "Разведка", "Наблюдатель с мачтой передаёт отметки вооружённому прикрытию. Он не входит в защищаемую пару.", route: blueScout[..^1]);
        Add("Север", "Дозор", "Зоркий", "Стерх Т", new(900, 1040), new(1100, 1000),
            "Разведывай позицию; Доложи Альфа", "Воздушная разведка", "Воздушный обзор проверяет центральную площадь над крышами, меняет точку при потере отметок и возвращается с запасом энергии.");
        Add("Юг", "Смотритель", "Луч", "Кречет Л", new(1520, 1440), new(1500, 1000),
            "Разведывай позицию; Доложи Бета", "Воздушная разведка", "Воздушный наблюдатель докладывает ведущему о подходах к восточному кольцу. Здания ограничивают обзор, полёт не открывает всю карту.");
        Add("Север", "Связь", "Маяк", "Кремень Связь", new(260, 1020), new(420, 1020),
            "К точке 420 1020", "Связь", "Узел связывает западную базу с движущимся поиском. Он расположен в стороне от главной полосы движения.");
        Add("Север", "Ретранслятор", "Сеть", "Риф Связь", new(1000, 1060), new(1080, 1060),
            "К точке 1080 1060", "Связь", "Центральный ретранслятор поддерживает настоящую сеть между улицами; потеря связи оставляет только последние сведения.");
        Add("Юг", "Связист", "Огонёк", "Кремень Связь", new(1760, 1440), new(1580, 1440),
            "К точке 1580 1440", "Связь", "Южный узел поддерживает связь защищаемого ведущего с прикрытием.");
        Add("Юг", "Узел", "Ретрансляция", "Риф Связь", new(1100, 1040), new(1160, 1040),
            "К точке 1160 1040", "Связь", "Центральный узел соединяет западное кольцо и наблюдателей с ведущим.");
        Add("Север", "Пост", "Отзвук", "Отзвук", new(430, 1040), new(430, 1040),
            "Доложи Линия", "Пост наблюдения", "Звук и видео на западном перекрёстке дают отдельные наблюдения. Доклад получает ближайший участник поиска.", observer: true);
        Add("Север", "Тепло", "Зарево", "Зарево", new(900, 980), new(900, 980),
            "Доложи Гроза", "Пост наблюдения", "Тепловой пост смотрит через центральную площадь и докладывает площадной поддержке.", observer: true);
        Add("Юг", "Восток", "Гало", "Гало", new(1260, 1060), new(1260, 1060),
            "Доложи Бета", "Пост наблюдения", "Активный радар и оптические каналы расходуют энергию и наблюдают центральную площадь.", observer: true);
        Add("Юг", "Слух", "Рокот", "Рокот", new(1210, 1424), new(1210, 1424),
            "Доложи Шквал", "Пост наблюдения", "Акустический пост замечает движение на южной улице и передаёт отметки прикрытию.", observer: true);

        Hunter("Север", "Смена", "Базис", "Оникс Двойка", new(220, 980), 1, 12);
        Hunter("Север", "Подхват", "Эстафета", "Морена Всплеск", new(240, 1000), 2, 8);
        Hunter("Север", "Усиление", "Восход", "Кварц Свод", new(260, 1020), 0, 12);
        Hunter("Север", "Последний", "Закат", "Оникс Двойка", new(280, 1000), 3, 8, 6);
        Hunter("Юг", "Страж", "Монолит", "Морена Всплеск", new(1760, 1000), 2, 16, 3);
        Hunter("Юг", "Резерв", "Раскат", "Кварц Свод", new(1780, 1400), 0, 8, 5);
        var plan = PreparedRelays.Connect(PreparedTeams.Compose(seed, [.. machines], "Альфа", "Бета"),
            catalog, "Маяк", "Сеть", "Огонёк", "Ретрансляция");
        foreach (var (author, warehouse, dispatches) in new[]
        {
            ("Альфа", "Резерв Красных", new ReserveDispatch[] { new("Базис", 390_000_000), new("Эстафета", 930_000_000),
                new("Восход", 1_470_000_000), new("Закат", 2_010_000_000) }),
            ("Бета", "Резерв Синих", new ReserveDispatch[] { new("Монолит", 930_000_000), new("Раскат", 2_010_000_000) })
        })
        {
            string terminal = plan.Terminals.Single(t => t.Addresses?.Contains(author) == true).Id;
            plan = PreparedRotation.Compose(plan, warehouse, author, terminal, dispatches, 30_000_000, 120_000_000);
        }
        return plan with { Actors = [.. plan.Actors.Select(a => a.Actor is "Альфа" or "Бета" ? a with
        {
            InitialInfo = a.InitialInfo + " По исходному плану развёрнуто пятнадцать машин своей стороны. " +
                (a.Side == "Север" ? "Четыре конечных резерва ожидаются около 9:00, 18:00, 27:00 и 36:00. " :
                    "Два конечных резерва прикрытия ожидаются около 18:00 и 36:00. ") +
                "Занятый вход задерживает ввод; новая техника затем проходит свой путь. " +
                "В исходном задании защищаемые корпуса Синих — гусеничный разведчик Парус и колёсная грузовая платформа Караван. " +
                "Красным нужно уничтожить оба корпуса; Синим — сохранить хотя бы один до конца 45 минут. Потеря привода или оружия сама по себе не означает уничтожение корпуса. " +
                "Текущий состав защищаемых машин задаёт подготовка. Улицы дают выбор между разнесёнными маршрутами и прикрытием соседнего перекрёстка. " +
                "Можно выбрать Заречье с разрушенными кварталами: основные уличные кольца сохраняются, укрытия и обзор меняются."
        } : a)] };
    }
}
