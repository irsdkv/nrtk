using Godot;

namespace Nrtk;

public partial class Workshop
{
    private string? placementId, conditionPart;

    private Placement? PickVehicle(bool allowNew)
    {
        var fleet = scenario.Vehicles.Where(v => v.Side == Side).ToArray();
        var current = fleet.FirstOrDefault(v => v.Vehicle == placementId) ??
            (allowNew && placementId == "" ? null : fleet.FirstOrDefault());
        var names = fleet.Select(v => v.Vehicle).ToList();
        if (allowNew) names.Add("+ Новый экземпляр");
        Labeled($"Техника · {Side}", Navigate("Placement", names,
            current == null ? fleet.Length : Array.IndexOf(fleet, current), i =>
            {
                placementId = i == fleet.Length ? "" : fleet[i].Vehicle;
                conditionPart = null;
            }));
        return current;
    }

    private void PlacementForm()
    {
        var current = PickVehicle(true);
        var name = current == null ? Entry("Имя экземпляра", "") : null;
        var builds = ReadyBuilds;
        var version = SelectField("Сборка и версия", builds.Select(Caption), current == null ? 0 :
            Array.FindIndex(builds, b => b.Id == current.BuildId && b.Version == current.Version));
        var radio = current == null && scenario.Terminals.Length > 0 ? RadioConnection() : null;
        var point = Coordinates(current?.Start.Position);
        var heading = Entry("Курс, рад", current?.Start.Heading.ToString() ?? "0");
        var terrain = new Terrain(scenario.Map);
        Note($"Карта «{terrain.Name}» · X от 0 до {terrain.Width} м, Y от 0 до {terrain.Height} м. Курс от +X к +Y. " +
            "Заряд, повреждения и отказы задаются в «Состоянии техники».");
        if (current != null)
        {
            if (scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == current.Vehicle))
                Note("Экземпляр в резерве. Координаты задают место поступления на карту.");
            form.AddChild(Act("Удалить экземпляр, его назначения и связи", () => RemoveVehicle(current)));
        }
        readPlan = () =>
        {
            string id = current?.Vehicle ?? name!.Text.Trim();
            if (current == null) CheckAddress(id);
            if (version.Selected < 0) throw new InvalidDataException("Выберите версию сборки.");
            var build = builds[version.Selected];
            if (point() is not { } at || !terrain.Contains(at))
                throw new InvalidDataException("Укажите обе координаты в пределах карты.");
            var start = new Pose(at, Parse<double>(heading.Text, "Курс"));
            var vehicle = current == null ? new Placement(id, build.Id, build.Version, start) { Side = Side }
                : current with { BuildId = build.Id, Version = build.Version, Start = start };
            var next = scenario with { Vehicles = current == null ? [.. scenario.Vehicles, vehicle] :
                scenario.Vehicles.Select(v => v == current ? vehicle : v).ToArray() };
            if (current == null)
            {
                // The compact one-machine goal continues to name only the original machine.
                next = next with { Goals = scenario.Goals.Select(g => g.Side == Side && g.Vehicles == null
                    ? g with { Vehicles = Fleet } : g).ToArray() };
                if (radio != null) next = radio(next, vehicle, build);
                next = next.ExplicitControl();
            }
            placementId = id;
            UpdatePlan(next);
        };
    }

    private void RemoveVehicle(Placement vehicle)
    {
        var id = vehicle.Vehicle;
        if (scenario.Goals[side].Vehicles?.Contains(id) ?? true)
            throw new InvalidDataException("Сначала выберите другие машины для цели стороны.");
        if (scenario.Actors.Any(a => a.Vehicle == id) || scenario.People.Any(p => p.Vehicle == id))
            throw new InvalidDataException("Сначала переназначьте акторов и людей этой машины.");
        if (scenario.Vehicles.Any(v => v.Mount?.Carrier == id))
            throw new InvalidDataException("Сначала уберите технику с носителя.");
        if (scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == id) ||
            scenario.WorkSites.Any(s => s.Vehicle == id) || scenario.WorkOrders.Any(o => o.Vehicle == id) ||
            scenario.SupplyRoutes.Any(r => r.Recipient == id) || scenario.Deliveries.Any(d => d.Order.Recipient == id))
            throw new InvalidDataException("Сначала уберите экземпляр из запаса, работ и поставок.");
        var nodes = scenario.Terminals.Where(t => t.Vehicle == id).Select(t => t.Id).ToHashSet();
        var links = scenario.Links.Where(l => nodes.Contains(l.From) || nodes.Contains(l.To)).Select(l => l.Id).ToHashSet();
        if (scenario.Networks.Any(w => links.Contains(w.Link)))
            throw new InvalidDataException("Сначала снимите расписание внешней связи с каналов этой машины.");
        bool Keep(PermissionKey key) => key.Endpoint != id &&
            !(key.Kind is PermissionKind.Live or PermissionKind.Telemetry && key.Scope == id);
        placementId = null;
        UpdatePlan(scenario with
        {
            Vehicles = scenario.Vehicles.Where(v => v != vehicle).ToArray(),
            Functions = scenario.Functions.Where(f => f.Vehicle != id).ToArray(),
            Permissions = scenario.Permissions.Where(p => Keep(p.Key)).ToArray(),
            PermissionAdmins = scenario.PermissionAdmins.Where(a => Keep(a.Key)).ToArray(),
            Actors = scenario.Actors.Select(a => a with { Feeds = a.Feeds.Where(f => f.Source != id).ToArray() }).ToArray(),
            Terminals = scenario.Terminals.Where(t => t.Vehicle != id).ToArray(),
            Links = scenario.Links.Where(l => !links.Contains(l.Id)).ToArray(),
            Outages = scenario.Outages.Where(o => !links.Contains(o.Link)).ToArray()
        });
    }

    private void ConditionForm()
    {
        if (PickVehicle(false) is not { } vehicle) return;
        var build = ReadyBuilds.FirstOrDefault(b => b.Id == vehicle.BuildId && b.Version == vehicle.Version);
        if (build == null) { Note("Выберите доступную версию в «Составе и размещении»."); return; }
        var design = build.Design;
        var ids = design.Parts.Select(p => p.Id).ToArray();
        int index = Math.Max(0, Array.IndexOf(ids, conditionPart));
        string id = ids[index];
        var current = vehicle.Conditions.FirstOrDefault(c => c.Part == id);
        var part = design.Get(id).Profile;
        var power = part.Power ?? PowerProfile.Standard(part.Kind, build.Assembly);
        void Save(Placement edited) => UpdatePlan(scenario with
        {
            Vehicles = scenario.Vehicles.Select(v => v == vehicle ? edited : v).ToArray()
        });
        Note($"{Caption(build)}. Оставьте поле пустым для значения сборки. Звёздочкой отмечены изменённые части.");
        var charges = Entry("Зарядов нагрузки, шт.", vehicle.Charges?.ToString() ?? "");
        charges.PlaceholderText = $"По сборке · {build.Assembly.Charges}";
        Labeled("Часть", Navigate("ConditionPart", ids.Select(i => WorkshopNames.Part(design, i) +
            (vehicle.Conditions.Any(c => c.Part == i) ? " *" : "")), index, i => conditionPart = ids[i]));
        var durability = Entry("Прочность, ед.", current?.Durability?.ToString() ?? "");
        durability.PlaceholderText = $"По сборке · {part.Resistance.Durability}";
        var outage = Entry("Отказ до, с от начала", Seconds(current?.OutageUntilUs ?? 0));
        var energy = part.Kind == PartKind.Battery ? Entry("Заряд батареи, Дж", (current?.EnergyUj / 1_000_000m)?.ToString() ?? "") : null;
        var fuel = part.Kind == PartKind.Generator ? Entry("Остаток топлива, мл", current?.FuelMl?.ToString() ?? "") : null;
        if (energy != null) energy.PlaceholderText = $"По сборке · {power.CapacityUj / 1_000_000m}";
        if (fuel != null) fuel.PlaceholderText = $"По сборке · {power.FuelMl}";
        foreach (var input in new[] { charges, durability, energy, fuel })
            input?.AddThemeColorOverride("font_placeholder_color", Muted);
        string capacity = energy != null ? $" · заряд {power.CapacityUj / 1_000_000m} Дж" :
            fuel != null ? $" · топливо {power.FuelMl} мл" : "";
        Note($"Пределы сборки · зарядов {build.Assembly.Charges} · прочность {part.Resistance.Durability}{capacity}. " +
            "Нулевая прочность означает разрушение. Временный отказ возможен при ненулевой прочности.");
        if (vehicle.Conditions.Length != 0 || vehicle.Charges != null)
            form.AddChild(Act("Восстановить состояние всей машины по сборке", () =>
                Save(vehicle with { Conditions = [], Charges = null })));
        readPlan = () =>
        {
            int? count = string.IsNullOrWhiteSpace(charges.Text) ? null : Parse<int>(charges.Text, "Число зарядов");
            var condition = new PartCondition(id,
                string.IsNullOrWhiteSpace(durability.Text) ? null : Parse<double>(durability.Text, "Прочность"),
                string.IsNullOrWhiteSpace(outage.Text) ? 0 : Micros(outage, "Отказ до"),
                string.IsNullOrWhiteSpace(energy?.Text) ? null : Parse<decimal>(energy.Text, "Заряд батареи") * 1_000_000m,
                string.IsNullOrWhiteSpace(fuel?.Text) ? null : Parse<decimal>(fuel.Text, "Остаток топлива"));
            if (count < 0 || count > build.Assembly.Charges || condition.Durability < 0 ||
                condition.Durability > part.Resistance.Durability || condition.OutageUntilUs < 0 ||
                condition.Durability == 0 && condition.OutageUntilUs != 0 ||
                condition.EnergyUj < 0 || condition.EnergyUj > power.CapacityUj ||
                condition.FuelMl < 0 || condition.FuelMl > power.FuelMl)
                throw new InvalidDataException("Проверьте остатки и прочность в пределах от нуля до значений сборки. Разрушенной части не задают время восстановления.");
            var others = vehicle.Conditions.Where(c => c.Part != id);
            Save(vehicle with { Charges = count, Conditions = condition == new PartCondition(id)
                ? others.ToArray() : [.. others, condition] });
        };
    }

    private void GoalForm()
    {
        var goal = scenario.Goals[side];
        var sides = scenario.Goals.Select(g => g.Side).ToArray();
        var stop = SelectField("Общее завершение", ["По времени", .. sides.Select(s => $"Досрочно по цели «{s}»")],
            Array.IndexOf(sides, scenario.EndWhen) + 1);
        Note("Досрочное условие проверяется при старте и на событиях модели, в том числе между решениями. Итог каждой стороны определяется отдельно.");
        Note($"Цель «{Side}» · в заданной области нужна хотя бы одна выбранная машина с работающей функцией.");
        var center = Coordinates(goal.Center);
        var radius = Entry("Радиус цели, м", goal.RadiusM.ToString());
        var function = SelectField("Функция", ["Движение", "Наблюдение", "Нагрузка", "Контроллер", "Связь"], (int)goal.Function);
        var members = Fleet.ToDictionary(id => id, id => YesNo(id, goal.Vehicles?.Contains(id) ?? true));
        readPlan = () =>
        {
            var selected = members.Where(m => m.Value.Selected == 1).Select(m => m.Key).ToArray();
            var meters = Parse<double>(radius.Text, "Радиус цели");
            if (center() is not { } point || !new Terrain(scenario.Map).Contains(point) || meters <= 0 || selected.Length == 0)
                throw new InvalidDataException("Укажите центр в пределах карты, положительный радиус и хотя бы одну машину.");
            var next = goal with { Center = point, RadiusM = meters, Function = (FunctionKind)function.Selected, Vehicles = selected };
            UpdatePlan(scenario with
            {
                EndWhen = stop.Selected == 0 ? null : sides[stop.Selected - 1],
                Goals = scenario.Goals.Select(g => g == goal ? next : g).ToArray()
            });
        };
    }
}
