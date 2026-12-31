namespace Nrtk;

// Local preview includes affected service bindings. Collision, network and the
// complete plan are checked by Episode.Load when the player opens the battle.
public sealed record PlacementAssessment(Scenario? Result, string? Rejection, string[] Warnings)
{
    public string? GoalHint { get; init; }
    public string? Startup { get; init; }
    // Local required-function availability, not eligibility or future success.
    // Null means no required function or a reserve/mounted start not assessed here.
    public bool? GoalAvailableAtStart { get; init; }
    public FunctionKind? GoalFunction { get; init; }
    // The same local startup inspection as above, with authored damage and stock.
    // No network delivery, future readiness, reserve or carrier power prediction.
    public WorkshopAssessment? EquipmentAtStart { get; init; }

    public static PlacementAssessment Inspect(Scenario plan, Placement target, Build build, Build[] ready)
    {
        int index = Array.FindIndex(plan.Vehicles, v => ReferenceEquals(v, target));
        if (index < 0 || !ready.Any(b => ReferenceEquals(b, build)))
            return new(null, "Машина или версия изменилась. Выберите их заново.", []);
        var replacement = target with { BuildId = build.Id, Version = build.Version };
        var actors = plan.Actors.Where(a => a.Vehicle == target.Vehicle).ToArray();
        string section = "Участники → План полёта";
        try
        {
            foreach (var actor in actors) Flight.Validate(actor, build);
            section = "Состояние техники";
            var terrain = new Terrain(plan.Map);
            var unit = new BattleUnit(plan.SideOf(target.Vehicle), replacement, build, terrain);
            var warnings = new List<string>();
            section = "Старт с носителя";
            string carrier = target.Mount?.Carrier ?? target.Vehicle;
            bool mountedGroup = plan.Vehicles.Any(v => v.Mount?.Carrier == carrier);
            if (mountedGroup)
            {
                var group = new List<BattleUnit> { unit };
                foreach (var other in plan.Vehicles.Where(v => v.Vehicle == carrier || v.Mount?.Carrier == carrier))
                {
                    if (ReferenceEquals(other, target)) continue;
                    var pinned = ready.FirstOrDefault(b => b.Id == other.BuildId && b.Version == other.Version);
                    if (pinned == null)
                    {
                        warnings.Add($"Для проверки крепления укажите версию «{other.Vehicle}».");
                        continue;
                    }
                    group.Add(new(plan.SideOf(other.Vehicle), other, pinned, terrain));
                }
                if (group.FirstOrDefault(u => u.Vehicle == carrier) is { } parent)
                {
                    foreach (var child in group)
                        if (child.Launch.Mount is { } mount) child.Position = parent.Position.Then(mount.Offset);
                    Launches.Validate([.. group], terrain);
                }
            }

            section = "Терминалы машины";
            using var journal = plan.Terminals.Length != 0 || build.RemoteNodes != null ? new Journal() : null;
            if (journal != null)
            {
                TerminalProfile[] nodes = plan.Terminals.Length == 0 ? Terminals.Defaults([unit], actors) :
                    [.. plan.Terminals.Where(t => t.Vehicle == target.Vehicle)];
                if (plan.Terminals.Length != 0 && build.RemoteNodes != null && replacement != target && nodes.Length == 0)
                {
                    nodes = Terminals.Defaults([unit], [.. actors.Where(a => a.Local)]);
                    foreach (var node in nodes)
                        if (plan.Terminals.Any(t => t.Id == node.Id || t.Addresses?.Intersect(node.Addresses ?? []).Any() == true))
                            throw new InvalidDataException($"Имя или адрес «{node.Id}» уже используется в сети.");
                    plan = plan with { Terminals = [.. plan.Terminals, .. nodes] };
                    warnings.Add("В сеть войдут терминалы контроллера и выносных узлов. В «Сеть связи» задайте проводные направления и радио. Управление узлами назначьте отдельно.");
                }
                var terminals = new Terminals(nodes, [unit], terrain, journal, _ => []);
                if (build.RemoteNodes != null) unit.RemoteProblem = terminals.RadioProblem;
            }

            var power = unit.Allocate();
            // Local power does not model shared feeds or a reserve entering play later.
            string? limit = plan.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == target.Vehicle)
                ? "Машина в резерве." : mountedGroup ? "Старт с носителя не оценён." : null;
            string goalHint = "Машина не указана в цели стороны.";
            FunctionKind? required = null;
            bool? goalAvailableAtStart = null;
            foreach (var goal in plan.Goals.Where(g => g.Side == unit.Side))
            {
                if (plan.GoalArea(goal) is not { } area)
                {
                    goalHint = "В этом режиме нет обязательной функции.";
                    continue;
                }
                if (goal.Vehicles?.Contains(unit.Vehicle) == false) continue;
                required = goal.Function;
                string? problem = unit.Unavailable(goal.Function, power);
                string name = FunctionName(goal.Function);
                goalAvailableAtStart = limit == null ? problem == null : null;
                goalHint = $"Для цели нужна функция «{name}». " +
                    (limit ?? (problem == null ? "На борту при старте доступна." : "На борту при старте недоступна."));
                if (problem != null)
                    warnings.Add($"Цель стороны требует «{name}». На старте недоступно · {problem}.");
                if (build.Design.Owner(FunctionKind.Drive) == null && unit.Pose.Position.DistanceTo(area.Center) > area.RadiusM)
                    warnings.Add("Машина вне целевой зоны и не сможет добраться туда своим ходом.");
            }
            foreach (var f in plan.Functions.Where(f => f.Vehicle == unit.Vehicle && f.Actor != null))
            {
                string? issue = f.Function switch
                {
                    FunctionKind.Controller when build.RemoteNodes == null => "Нет выносных узлов",
                    FunctionKind.Mechanics when !unit.Mechanisms().Any() =>
                        "Нет подвижных узлов или разъёмных креплений для управления",
                    FunctionKind.Mechanics => unit.Unavailable(FunctionKind.Controller, power) is { } reason
                        ? $"Контроллер · {reason}" : null,
                    _ => unit.Unavailable(f.Function, power)
                };
                if (issue != null) warnings.Add($"{f.Actor} · {FunctionProfile.Label(f.Function)} · {issue}.");
            }
            if (plan.Actors.Any(a => a.Feeds.Any(f => f.Source == unit.Vehicle && f.Live)) &&
                unit.Unavailable(FunctionKind.Camera, power) is { } camera)
                warnings.Add($"Поток наблюдений с этой машины недоступен на старте · {camera}.");
            if (build.Flight != null && actors.All(a => a.Flight == null))
                warnings.Add("Нет плана полёта. Задайте его в «Участниках» и назначьте управление движением.");

            if (replacement != target)
            {
                section = "План обслуживания";
                var previous = plan;
                if (ready.FirstOrDefault(b => b.Id == target.BuildId && b.Version == target.Version) is { } pinned)
                    plan = PreparedEndurance.RebindService(plan, target, pinned, build, warnings);
                var vehicles = plan.Vehicles.ToArray();
                vehicles[index] = replacement;
                plan = plan with { Vehicles = vehicles };
                ValidateServiceChange(previous, plan, target.Vehicle, new(2, ready));
            }
            string Status(FunctionKind function, string label) => required == function ? "" :
                $"{label} {(unit.Unavailable(function, power) == null ? "+" : "−")}   ";
            return new(plan, null, [.. warnings])
            {
                GoalHint = goalHint,
                GoalAvailableAtStart = goalAvailableAtStart,
                GoalFunction = required,
                EquipmentAtStart = limit == null ? WorkshopAssessment.Inspect(unit, power) : null,
                Startup = limit == null ? Status(FunctionKind.Drive, "Ход") + Status(FunctionKind.Camera, "Обзор") +
                    Status(FunctionKind.Payload, "Нагрузка") + $"Зарядов {unit.InitialCharges}" : null
            };
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            string hint = section == "Терминалы машины" && plan.Terminals.Length != 0
                ? " В «Сеть связи» проверьте каналы и снимите несовместимые терминалы перед заменой." : "";
            return new(null, $"{section} · {error.Message}" + hint, []);
        }
    }

    private static void ValidateServiceChange(Scenario before, Scenario after, string vehicle, Catalog catalog)
    {
        var oldStock = before.Stock.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.ToArray());
        var newStock = after.Stock.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.ToArray());
        var changed = oldStock.Keys.Concat(newStock.Keys).Where(id =>
            !(oldStock.GetValueOrDefault(id) ?? []).SequenceEqual(newStock.GetValueOrDefault(id) ?? [])).ToHashSet();
        bool Affected(WorkOrder w) => w.Vehicle == vehicle || w.Item != null && changed.Contains(w.Item) ||
            w.Kind == WorkKind.RepairStock && changed.Contains(w.Part);
        foreach (var work in after.WorkOrders.Where(Affected))
        {
            if (after.WorkOrders.Count(w => w.Id == work.Id) != 1)
                throw new InvalidDataException($"Название работы «{work.Id}» повторяется.");
            Works.ValidateOrder(after, catalog, work);
        }
        foreach (var item in after.Stock.Where(i => i.Kind == StockKind.Equipment && i.Id == vehicle))
            Works.ValidateIntake(after, catalog, item);
        var jobs = before.WorkOrders.Where(Affected).Select(w => w.Id)
            .Concat(after.WorkOrders.Where(Affected).Select(w => w.Id)).ToHashSet();
        foreach (var delivery in after.Deliveries.Where(d => d.Order.Recipient == vehicle ||
            changed.Contains(d.Order.Item) || d.Order.WorkId != null && jobs.Contains(d.Order.WorkId)))
            if (Supply.Check(after, delivery.Order, catalog) is { } problem)
                throw new InvalidDataException($"Заявка «{delivery.Order.Id}» · {problem}. Проверьте снабжение перед заменой сборки.");
    }

    private static string FunctionName(FunctionKind function) => function switch
    {
        FunctionKind.Drive => "Движение",
        FunctionKind.Camera => "Наблюдение",
        FunctionKind.Radio => "Связь",
        FunctionKind.Controller => "Контроллер",
        _ => FunctionProfile.Label(function)
    };
}
