using Godot;

namespace Nrtk;

public partial class Workshop
{
    private int functionIndex, rightsTab, keyIndex;
    private (string Actor, string Primary, string Vehicle)? assignmentChoice;
    private string? stock;

    private void Assignments(ActorProfile actor)
    {
        string[] fleet = Fleet;
        if (fleet.Length == 0) { Note("У стороны нет машин."); return; }
        string vehicle = assignmentChoice?.Vehicle ?? (fleet.Contains(actor.Vehicle) ? actor.Vehicle : fleet[0]);
        var kinds = FunctionProfile.Kinds;
        var kind = kinds[functionIndex];
        Labeled("Машина", Navigate("Machine", fleet, Array.IndexOf(fleet, vehicle),
            i => assignmentChoice = (actor.Actor, actor.Vehicle, fleet[i])));
        Labeled("Функция", Navigate("Function", kinds.Select(FunctionProfile.Label), functionIndex, i => functionIndex = i));
        var function = scenario.Functions.Single(f => f.Vehicle == vehicle && f.Function == kind);
        string[] people = People;
        var assigned = SelectField("Управляет в начале", ["Никто", .. people], Array.IndexOf(people, function.Actor) + 1);
        Note(kind switch
        {
            FunctionKind.Camera => "Управляющий включает и выключает датчики. Получение наблюдений задаётся в «Данных машин».",
            FunctionKind.Mechanics => "Управляющий перемещает механизмы и освобождает крепления. Сведения о механизмах приходят ему с телеметрией.",
            FunctionKind.Controller => "Управляющий выбирает и развёртывает выносные узлы связи, если они есть в сборке.",
            FunctionKind.Payload => "Управляющий применяет установленную нагрузку с учётом её состояния и доступного запаса.",
            _ => "Управляющий задаёт движение машины. Для старта аппарата проверьте план полёта в «Участниках»."
        });
        if (vehicle != actor.Vehicle)
            Note($"Назначение и права относятся к машине «{vehicle}». " + (actor.Vehicle == ""
                ? $"У участника «{actor.Actor}» нет основной машины."
                : $"Основная машина участника «{actor.Actor}» — «{actor.Vehicle}»."));
        Note("Команды подаёт назначенный участник с допуском. Право смены позволяет назначить другого участника с допуском или освободить функцию.");
        GrantHeader("Участник", PermissionKind.Candidate, PermissionKind.ManageFunction);
        var edits = new Dictionary<PermissionKey, OptionButton>();
        foreach (string name in people)
        {
            var left = GrantField(name, new(name, PermissionKind.Candidate, vehicle, kind), edits);
            GrantField("", new(name, PermissionKind.ManageFunction, vehicle, kind), edits, left);
        }
        Note($"Если человек принимает или сдаёт управление, подготовка занимает {Seconds(scenario.HandoverUs)} с. До её завершения действует прежнее назначение. Отсчёт начинается при получении распоряжения машиной.");
        var row = Row();
        row.AddChild(Act("Подготовка смены", () => { staffTab = 2; ShowPlanDetails(0, 7); }));
        if (function.Actor != null)
        {
            var holder = scenario.Actors.Single(a => a.Actor == function.Actor);
            row.AddChild(Act("Данные управляющего", () => { communicationTab = 2; ShowPlanDetails(4, actor: holder); }));
            row.AddChild(Act("Программа управляющего", () => ShowPlanDetails(7, actor: holder)));
            if (!holder.Program.External)
            {
                if (holder.Role is not (ActorRole.Operator or ActorRole.Onboard))
                    Note("Контрольная программа подаёт команды машине только в роли оператора или бортового актора.");
                else if (holder.Vehicle != vehicle)
                    Note(ReferenceHints.CanName(vehicle)
                        ? $"Для выбора этой машины укажите контрольной программе «Машина {vehicle}» и подключите телеметрию."
                        : ReferenceHints.VehicleNameWarning);
            }
        }
        readPlan = () =>
        {
            var updated = ReadGrants(edits);
            var target = assigned.Selected == 0 ? null : people[assigned.Selected - 1];
            if (target != null && InStaffReserve(target))
                throw new InvalidDataException("Оператор в резерве. Передайте ему управление после прибытия.");
            if (target != null && !updated.Permissions.Any(p => p.Allowed &&
                p.Key == new PermissionKey(target, PermissionKind.Candidate, vehicle, kind)))
                throw new InvalidDataException($"Разрешите допуск к назначению для «{target}» или смените управляющего.");
            UpdatePlan(updated with
            {
                Functions = scenario.Functions.Select(f => f == function ? f with { Actor = target } : f).ToArray()
            });
        };
    }

    private void Rights(ActorProfile actor)
    {
        form.AddChild(Navigate("Rights", ["Поручения", "Выдача запасов", "Распорядители прав"], rightsTab, i => rightsTab = i));
        if (rightsTab == 1) { Stocks(actor); return; }
        if (rightsTab == 2) { Admins(actor); return; }
        var edits = new Dictionary<PermissionKey, OptionButton>();
        Note("По умолчанию руководитель вправе поручать задачи только прямым подчинённым. Для изменения чужих задач нужны оба права.");
        GrantHeader("Адресат", PermissionKind.AssignTask, PermissionKind.AmendOthers);
        foreach (var name in People.Where(id => id != person))
        {
            var left = GrantField(name, new(actor.Actor, PermissionKind.AssignTask, name), edits);
            GrantField("", new(actor.Actor, PermissionKind.AmendOthers, name), edits, left);
        }
        if (edits.Count != 0) readPlan = () => UpdatePlan(ReadGrants(edits));
        else Note("Добавьте ещё одного актора своей стороны.");
    }

    private void GrantHeader(string title, PermissionKind left, PermissionKind right)
    {
        var row = Row();
        var caption = Text(title, 14, Muted, true);
        caption.CustomMinimumSize = new(245, 22);
        row.AddChild(caption);
        foreach (var kind in new[] { left, right })
        {
            var label = Text(Permission.Label(kind), 14, Muted, true);
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(label);
        }
    }

    private OptionButton GrantField(string label, PermissionKey key, Dictionary<PermissionKey, OptionButton> edits,
        OptionButton? left = null)
    {
        bool inherited = key.Kind == PermissionKind.AssignTask &&
            scenario.Actors.Any(a => a.Actor == key.Endpoint && a.Superior == key.Actor);
        var field = Choice([inherited ? "По подчинению · да" : "Не задано", "Разрешить", "Запретить"]);
        var permission = scenario.Permissions.SingleOrDefault(p => p.Key == key);
        field.Select(permission == null ? 0 : permission.Allowed ? 1 : 2);
        field.TooltipText = Permission.Label(key.Kind);
        field.ItemSelected += _ => MarkFields();
        edits.Add(key, field);
        if (left == null) Labeled(label, field);
        else
        {
            field.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            left.GetParent().AddChild(field);
        }
        return field;
    }

    private Scenario ReadGrants(Dictionary<PermissionKey, OptionButton> edits)
    {
        var permissions = scenario.Permissions.ToDictionary(p => p.Key);
        foreach (var (key, field) in edits)
        {
            if (field.Selected == 0) permissions.Remove(key);
            else permissions[key] = new(key, field.Selected == 1);
        }
        var next = scenario with { Permissions = [.. permissions.Values] };
        RequireAdminKeys(next);
        return next;
    }

    private void Stocks(ActorProfile actor)
    {
        var board = scenario.Boards.FirstOrDefault(b => b.Side == Side);
        if (board == null) { NeedWarehouse(); return; }
        string[] items = scenario.Permissions.Where(p => p.Key.Kind == PermissionKind.IssueStock && p.Key.Endpoint == board.Address)
            .Select(p => p.Key.Scope!).Distinct().ToArray();
        int index = Array.IndexOf(items, stock);
        if (index < 0) index = stock == "" ? items.Length : 0;
        Labeled("Запас", Navigate("Stock", [.. items, "+ Новый запас"], index,
            i => stock = i == items.Length ? "" : items[i]));
        var name = index == items.Length ? Entry("Название запаса", "") : null;
        var edits = new Dictionary<PermissionKey, OptionButton>();
        var key = new PermissionKey(actor.Actor, PermissionKind.IssueStock, board.Address,
            Scope: index == items.Length ? "" : items[index]);
        var allow = GrantField("Выдача запаса", key, edits);
        Note($"Место учёта — «{board.Address}». Разрешение не создаёт запасы.");
        form.AddChild(Act("Открыть склад и резерв", () => { provisionTab = provisionRow = 0; ShowPlanDetails(0, 8); }));
        readPlan = () =>
        {
            string id = name?.Text.Trim() ?? key.Scope!;
            if (name != null && (id == "" || items.Contains(id) || allow.Selected == 0))
                throw new InvalidDataException("Введите новое название и укажите разрешение или запрет.");
            var next = ReadGrants(new() { [key with { Scope = id }] = allow });
            stock = id;
            UpdatePlan(next);
        };
    }

    private void Admins(ActorProfile actor)
    {
        var keys = EditableKeys(scenario).Where(k => k.Actor == actor.Actor).ToArray();
        if (keys.Length == 0) { Note("Сначала задайте право или источник данных этого актора."); return; }
        keyIndex = Math.Min(keyIndex, keys.Length - 1);
        var key = keys[keyIndex];
        string Label(PermissionKey k) => $"{Permission.Label(k.Kind)} · {k.Endpoint}" +
            (k.Function is { } f ? $" · {FunctionProfile.Label(f)}" : k.Scope == null ? "" : $" · {k.Scope}");
        form.AddChild(Navigate("AdminKey", keys.Select(Label), keyIndex, i => keyIndex = i));
        Note($"Кто вправе выдать или отозвать выбранное право у «{actor.Actor}» во время боя?");
        if (key.Kind == PermissionKind.Candidate)
            Note("Отзыв допуска освобождает функцию, если ею управляет этот актор. Повторная выдача допуска сама по себе не возвращает управление.");
        if (key.Kind is PermissionKind.Telemetry or PermissionKind.Live)
            Note("После отзыва новые данные этого вида недоступны. Уже полученные сведения сохраняются.");
        var admins = People.Where(id => id != actor.Actor).ToDictionary(id => id,
            id => YesNo(id, scenario.PermissionAdmins.Contains(new(id, key))));
        if (admins.Count == 0) { Note("Актор не может расширить свои права сам."); return; }
        readPlan = () => UpdatePlan(scenario with
        {
            PermissionAdmins = [.. scenario.PermissionAdmins.Where(a => a.Key != key),
                .. admins.Where(p => p.Value.Selected == 1).Select(p => new PermissionAdmin(p.Key, key))]
        });
    }

    private static void RequireAdminKeys(Scenario next)
    {
        var keys = EditableKeys(next).ToHashSet();
        if (next.PermissionAdmins.FirstOrDefault(m => !keys.Contains(m.Key)) is { } admin)
            throw new InvalidDataException($"Сначала снимите распорядителя «{admin.Actor}» для «{admin.Key.Actor}» в разделе «Полномочия» · {Permission.Label(admin.Key.Kind)}.");
    }

    private static IEnumerable<PermissionKey> EditableKeys(Scenario data)
    {
        foreach (var p in data.Permissions.Concat(data.TaskDefaults())) yield return p.Key;
        foreach (var a in data.Actors)
        foreach (string source in a.Feeds.Select(f => f.Source).Append(a.Vehicle).Where(id => id != "").Distinct())
        {
            yield return new(a.Actor, PermissionKind.Telemetry, a.Actor, Scope: source);
            yield return new(a.Actor, PermissionKind.Live, a.Actor, Scope: source);
        }
        foreach (var b in data.Boards)
        foreach (var g in b.Grants)
        {
            yield return new(g.Actor, PermissionKind.BoardRead, b.Address, Scope: g.Scope);
            yield return new(g.Actor, PermissionKind.BoardPublish, b.Address, Scope: g.Scope);
            yield return new(g.Actor, PermissionKind.BoardEdit, b.Address, Scope: g.Scope);
        }
    }

    private OptionButton YesNo(string label, bool yes) => SelectField(label, ["Нет", "Да"], yes ? 1 : 0);
}
