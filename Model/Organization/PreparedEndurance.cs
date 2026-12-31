namespace Nrtk;

// A separate playable battle. The small ContestPresets exercises remain unchanged.
public static class PreparedEndurance
{
    public const int MinDefenders = 10, MaxDefenders = 16, MaxMachines = 300;
    public const long BudgetLimit = 4_500;
    private const long Second = 1_000_000, Minute = 60 * Second;
    private const int SupportMachines = 6, InitialAttackers = 12;
    private const string ServiceScope = "обслуживание";

    public static Build[] DefaultDefenders(Catalog catalog) =>
    [
        Pick(catalog, "Кварц Клин"), Pick(catalog, "Кварц Клин"),
        Pick(catalog, "Кварц Башня"), Pick(catalog, "Кварц Башня"),
        Pick(catalog, "Оникс Двойка"), Pick(catalog, "Морена Всплеск"),
        Pick(catalog, "Пласт Луч"), Pick(catalog, "Пласт Луч"),
        Pick(catalog, "Кремень Вышка"), Pick(catalog, "Пирит")
    ];

    // Custom published ground builds use exactly the same placement and budget rules.
    public static Build[] DefenseOptions(Catalog catalog) =>
        [.. catalog.Builds.Where(Supported).OrderBy(b => b.Origin?.Name ?? b.Id).ThenBy(b => b.Version)];

    public static Scenario Create(Scenario pass, Catalog catalog, string? playerSide,
        Build[]? defenders = null, int minutes = 60, int? attackerCount = null)
    {
        if (minutes is < 60 or > 180)
            throw new InvalidDataException("Для длительного боя выберите от 60 до 180 минут.");
        defenders ??= DefaultDefenders(catalog);
        if (defenders.Length is < MinDefenders or > MaxDefenders)
            throw new InvalidDataException($"Выберите от {MinDefenders} до {MaxDefenders} наземных машин обороны.");
        foreach (var build in defenders)
        {
            if (!catalog.Builds.Any(b => b == build))
                throw new InvalidDataException($"Опубликуйте и включите в каталог сборку «{build.Id}», версия {build.Version}.");
            if (!Supported(build))
                throw new InvalidDataException($"«{build.Id}» · для стартового места нужна наземная машина с приводом, шириной до 4 м и длиной до 7 м, без буксира и выносного комплекта. Воздушная разведка и связь входят в обеспечение отдельно.");
        }
        int attackers = attackerCount ?? InitialAttackers + minutes;
        int maximum = MaxMachines - defenders.Length - SupportMachines;
        if (attackers < InitialAttackers || attackers > maximum)
            throw new InvalidDataException($"Выберите от {InitialAttackers} до {maximum} машин атаки; всего в бою может быть не более {MaxMachines} машин, включая резерв и обеспечение.");

        var attack = pass.Goals[0].Side;
        var defense = pass.Goals[1].Side;
        if (playerSide != null && playerSide != attack && playerSide != defense)
            throw new InvalidDataException("Выберите одну из сторон боя.");
        string Lead(string side) => side == attack ? "Атака · старший" : "Оборона · старший";
        var center = new Point(460, 320);
        var machines = new List<PreparedMachine>();
        var attackDispatches = new List<ReserveDispatch>();
        var defenseDispatches = new List<ReserveDispatch>();

        PreparedMachine Add(string side, string name, Build build, Point start, Point target,
            bool scoring = true, string? charter = null, string? actorName = null)
        {
            string actor = actorName ?? name + " · борт";
            bool air = build.Flight != null;
            bool armed = build.PayloadOptions().Any(p => p.Charges > 0 && p.Effect.Impact.DamagePerEnergy > 0);
            bool scout = !armed && scoring;
            var profile = new ActorProfile(side, actor, name, target, true, armed, 15 * Second, true)
            {
                Role = ActorRole.Onboard, Human = false, Superior = actor == Lead(side) ? null : Lead(side),
                Division = air ? "Воздушная разведка" : armed ? "Поддержка позиции" : "Наблюдение и связь",
                Charter = charter ?? (scout ? "Разведывай позицию" : armed ? "Поддерживай позицию" : "Без воздействия"),
                InitialInfo = side == defense
                    ? "Не отдайте позицию. Все выбранные наземные машины — защищаемые платформы; уничтожение последней завершит бой. Резерв поддержки не заменяет их."
                    : "Захватите позицию или уничтожьте все защищаемые платформы. Резерв конечен, прибытие может задержать занятая точка.",
                Flight = air ? new(AirMode.Hover, 5, 1, LaunchAction.Vertical) : null,
                CruiseAltitudeM = air ? 14 : 0
            };
            if (scout || air) profile = profile with { Charter = profile.Charter + $"; Доложи {Lead(side)}" };
            var machine = new PreparedMachine(profile, build, new(start, side == attack ? 0 : Math.PI), scoring);
            machines.Add(machine);
            return machine;
        }

        for (int i = 0; i < defenders.Length; i++)
        {
            double lane = (i - (defenders.Length - 1) / 2d) * 4;
            Add(defense, $"Оборона {i + 1:00}", defenders[i], new(550 + i % 2 * 12, 320 + lane),
                new(475, 320 + lane), actorName: i == 0 ? Lead(defense) : null,
                charter: i == 0 ? "Оспаривай позицию" : null);
        }

        for (int i = 0; i < attackers - 2; i++)
        {
            bool initial = i < 10;
            int laneIndex = initial ? i : (i - 10) % 8;
            double y = 320 + (laneIndex - (initial ? 4.5 : 3.5)) * 5;
            Build build = (i % 6) switch
            {
                0 => Pick(catalog, "Кремень Вышка"),
                4 => Pick(catalog, "Кварц Свод"),
                _ => Pick(catalog, "Кварц Башня")
            };
            var machine = Add(attack, $"Атака {i + 1:000}", build,
                new(initial ? 260 - i % 2 * 15 : 40, y), new(445, y),
                actorName: i == 0 ? Lead(attack) : null,
                charter: i == 0 ? "Оспаривай позицию" : null);
            if (!initial)
            {
                // Two support machines below belong to the initial active force.
                long at = (long)(i - 9) * (minutes - 3) * Minute / (attackers - 11);
                attackDispatches.Add(new(machine.Operator.Vehicle, at));
            }
        }

        Build relay = Pick(catalog, "Кремень Связь"), airScout = Pick(catalog, "Зяблик Э");
        foreach (string side in new[] { attack, defense })
        {
            bool attacking = side == attack;
            string label = attacking ? "Атака" : "Оборона";
            Add(side, label + " · связь", relay, new(attacking ? 220 : 590, 320),
                new(attacking ? 360 : 530, 320), false);
            Add(side, label + " · воздушный обзор", airScout, new(attacking ? 240 : 570, 275),
                new(attacking ? 420 : 495, 300), false, "Разведывай позицию");
        }
        for (int i = 0; i < 4; i++)
        {
            var machine = Add(defense, $"Оборона · поддержка {i + 1}",
                Pick(catalog, i % 2 == 0 ? "Кварц Клин" : "Оникс Двойка"),
                new(610, 296 + i * 16), new(485, 296 + i * 16), false);
            defenseDispatches.Add(new(machine.Operator.Vehicle, (i + 1) * minutes * Minute / 5));
        }

        // Each side also fields its purchased observation and communication machines.
        var basis = new Scenario(1, "grove-1", pass.Seed, minutes * Minute, Second, 5 * Second, [], [],
            [new(attack, center, 36, FunctionKind.Drive), new(defense, center, 36, FunctionKind.Drive)])
        {
            PlayerSide = playerSide, EndWhen = attack, Contest = new(BattleKind.Endurance, 45),
            Budget = new(defense, BudgetLimit), Environment = pass.Environment
        };
        // Neighbours are legitimate replacement candidates, never automatic ownership changes.
        for (int i = 0; i < defenders.Length; i++)
            machines[i] = machines[i] with { ReliefActor = machines[(i + 1) % defenders.Length].Operator.Actor };
        var plan = PreparedTeams.Compose(basis, [.. machines], Lead(attack), Lead(defense));
        string Hub(string actor) => plan.Terminals.Single(t => t.Addresses?.Contains(actor) == true).Id;
        plan = RelayThrough(plan, Hub(Lead(attack)), Hub("Атака · связь · борт"));
        plan = RelayThrough(plan, Hub(Lead(defense)), Hub("Оборона · связь · борт"));
        plan = PreparedRotation.Compose(plan, "Резерв атаки", Lead(attack), Hub("Атака · связь · борт"),
            [.. attackDispatches], 20 * Second, 70 * Second);
        plan = PreparedRotation.Compose(plan, "Резерв обороны", Lead(defense), Hub("Оборона · связь · борт"),
            [.. defenseDispatches], 15 * Second, 45 * Second);
        var reserveGrants = new List<Permission>
        {
            new(new("Оборона · связь · борт", PermissionKind.IssueStock, "Резерв обороны", Scope: PreparedRotation.Scope))
        };
        if (attackDispatches.Count > 0)
            reserveGrants.Add(new(new("Атака · связь · борт", PermissionKind.IssueStock,
                "Резерв атаки", Scope: PreparedRotation.Scope)));
        plan = plan with { Permissions = [.. plan.Permissions, .. reserveGrants] };
        return AddService(plan, defense, Lead(defense), "Оборона · связь",
            [.. machines.Take(defenders.Length)],
            [.. machines.Where(m => m.Operator.Side == defense).Skip(defenders.Length)]);
    }

    private static Scenario AddService(Scenario plan, string side, string author,
        string workshop, PreparedMachine[] defenders, PreparedMachine[] support)
    {
        const string warehouse = "Резерв обороны";
        const string materials = "Материалы для ремонта";
        // The same purchased quantity may be spent on the fitted component that
        // needs work. Repairs retain that component's serial, energy and charges.
        var stock = new List<StockItem>
        {
            new(materials, warehouse, ServiceScope, StockKind.Consumable, defenders.Length)
        };
        var work = new List<WorkOrder>();
        var routes = new List<SupplyRoute>();
        foreach (var machine in defenders.Concat(support))
        {
            string vehicle = machine.Operator.Vehicle;
            foreach (var part in machine.Build.Design.Parts.Where(p =>
                machine.Build.Design.Installed(p.Id) && WorkOrder.MountAllows(machine.Build, p, WorkKind.Repair)))
                work.Add(new($"Ремонт {vehicle} / {part.Id}", workshop, vehicle, part.Id,
                    WorkKind.Repair, 180 * Second, materials));
            if (!plan.SupplyRoutes.Any(r => r.Warehouse == warehouse && r.Recipient == vehicle))
                routes.Add(new(warehouse, vehicle, true, 1, 15 * Second, 45 * Second));
        }
        foreach (var machine in defenders)
        {
            string vehicle = machine.Operator.Vehicle;
            var battery = machine.Build.Design.Parts.FirstOrDefault(p => p.Profile.Kind == PartKind.Battery &&
                WorkOrder.MountAllows(machine.Build, p, WorkKind.Replace));
            if (battery != null)
            {
                string spare = vehicle + " · батарея";
                var power = battery.Profile.Power ?? PowerProfile.Standard(PartKind.Battery, machine.Build.Assembly);
                stock.Add(new(spare, warehouse, ServiceScope, StockKind.Battery, Spare: new(spare,
                    WorkOrder.Model(machine.Build, battery.Id), battery.Profile.Resistance.Durability, power.InitialUj)));
                work.Add(new(spare, workshop, vehicle, battery.Id, WorkKind.Replace, 45 * Second, spare));
            }
        }
        return plan with
        {
            Permissions = [.. plan.Permissions,
                new(new(author, PermissionKind.IssueStock, warehouse, Scope: ServiceScope)),
                new(new("Оборона · связь · борт", PermissionKind.IssueStock, warehouse, Scope: ServiceScope))],
            Stock = [.. plan.Stock, .. stock], SupplyRoutes = [.. plan.SupplyRoutes, .. routes],
            WorkSites = [new(workshop, side, 2, workshop, 10 * Second)], WorkOrders = [.. work],
            People = [new("Техник обороны 1", side, false, true, 0, 0, workshop),
                new("Техник обороны 2", side, false, true, 0, 0, workshop)]
        };
    }

    // The purchased mobile relay carries inter-machine traffic; its loss has a real consequence.
    private static Scenario RelayThrough(Scenario plan, string oldHub, string relay) => plan with
    {
        Links = [.. plan.Links.Select(l => l.From == relay || l.To == relay ? l : l with
            { From = l.From == oldHub ? relay : l.From, To = l.To == oldHub ? relay : l.To })]
    };

    private static bool Supported(Build build) => build.Flight == null && build.RemoteNodes == null &&
        build.Design.Owner(FunctionKind.Drive) != null &&
        build.Design.Root.Profile.WidthM <= 4 && build.Design.Root.Profile.LengthM <= 7 &&
        build.Drive.RadiusM <= 4 && !build.Design.Parts.Any(p => build.Design.Towed(p.Id));

    private static Build Pick(Catalog catalog, string name) =>
        catalog.Builds.First(b => b.Origin?.Name == name && b.Version == 1);
}
