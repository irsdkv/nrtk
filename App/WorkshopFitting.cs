using Godot;

namespace Nrtk;

public partial class Workshop
{
    private WorkshopAssessment report = null!;
    private sealed record Fitting(Build Build, WorkshopAssessment Report, bool FromFields);
    private Fitting? trial;
    private (Button Button, bool ContinuesFit) offer;
    private string? SelectedIssue
    {
        get
        {
            if (report.Problem != null || !Design.Installed(selected)) return null;
            if (Current.Profile.Kind == PartKind.Generator && !Outputs(Design).Any())
                return "У генератора нет провода";
            return report.Functions.FirstOrDefault(f => f.Part == selected && f.Problem != null)?.Problem;
        }
    }

    private void Preview(Build candidate)
    {
        trial = new(candidate, WorkshopAssessment.Inspect(candidate), editor.Visible);
        editor.Hide();
        DisplayBuild(candidate, trial.Report, true);
        Guide();
    }

    private void CancelTrial()
    {
        editor.Visible = trial!.FromFields;
        trial = null;
        DisplayBuild(draft, report, true);
        Say(dirty ? "Примерка отменена. Правки остались в полях." : "Примерка отменена. Рабочая копия не изменилась.");
    }

    private void AcceptTrial()
    {
        var accepted = trial!.Build;
        trial = null;
        var hint = new UndoHint("размещение", PartName(selected));
        if (accepted.Design.Get(selected) == Current)
        {
            var added = accepted.Design.Connections.Except(Design.Connections).FirstOrDefault();
            var removed = Design.Connections.Except(accepted.Design.Connections).FirstOrDefault();
            var link = added ?? removed;
            string action = added == null ? "отключение" : removed == null ? "подключение" : "правка линии";
            hint = link == null ? new("примерка", PartName(selected))
                : new(action, $"{PartName(link.From)} → {PartName(link.To)}");
        }
        Replace(accepted, selected, hint);
        if (report.Problem != null) Say(report.Problem, true);
        else if (offer.ContinuesFit && Design.Installed(selected))
            Say($"Изменение применено. Для подключения выберите «{offer.Button.Text}».\nМожно сохранить версию и без подключения.", untilEdit: true);
        else if (SelectedIssue is { } reason)
            Say($"Изменение применено. {reason}. Выберите «Проверить» или вернитесь на слой «Сборка».\nСохранить версию можно и с этим ограничением.", untilEdit: true);
        else Say("Изменение применено к рабочей копии. Его можно отменить.\nСохраните версию, чтобы затем назначить её машине в подготовке.", untilEdit: true);
    }

    private void Guide()
    {
        Say(trial != null ? "Сравните параметры и соединения. Чтобы изменить рабочую копию, подтвердите примерку справа. Esc отменит примерку." :
            dirty ? (section.GetItemId(page) is 1 or 3
                ? "Изменения пока в полях. Нажмите «Примерить», затем подтвердите или отмените примерку."
                : "Изменения пока в полях. Нажмите «Применить», чтобы увидеть результат, или «Сбросить поля» для отмены.") :
            view.Layer switch
            {
                Service.Mount => "Перетащите модуль к свободной точке или выберите место в настройках размещения. Проверьте, какие линии разорвутся.",
                Service.Power => "Энергия идёт от источника к потребителю. Для зарядки батареи нужен отдельный выход генератора.",
                Service.Data => "Стрелка показывает направление передачи. Камера отправляет данные контроллеру. Для двустороннего обмена нужны две линии.",
                Service.Control => "Команда идёт от контроллера к устройству. Питание и обратная передача данных проверяются отдельно.",
                _ => "Выберите узел на модели или в списке. Примерка покажет, как изменятся масса, соединения и работа машины."
            });
    }

    private Label CardText(string text, bool warning = false, bool invalid = false)
    {
        var label = AtlasUi.Text(text, 15, invalid ? AtlasUi.Rust : warning ? new("853f1c") : AtlasUi.Ink);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        if (warning || invalid)
        {
            var style = Box(invalid ? new("fbe5df") : AtlasUi.Warm);
            style.BorderWidthLeft = 3;
            style.BorderColor = invalid ? AtlasUi.Rust : new("bc7922");
            style.ContentMarginTop = style.ContentMarginBottom = 7;
            label.AddThemeStyleboxOverride("normal", style);
        }
        overview.AddChild(label);
        return label;
    }

    private void MetricRow(string name, string value, string? previous = null)
    {
        overview.AddChild(new ColorRect { Color = AtlasUi.Rule, CustomMinimumSize = new(0, 1) });
        var row = new HBoxContainer();
        var caption = AtlasUi.Text(name, 14, AtlasUi.Ink);
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.AddChild(caption);
        if (previous != null) row.AddChild(AtlasUi.Text(previous + "   →   ", 14, AtlasUi.Muted));
        row.AddChild(AtlasUi.Text(value, 15, AtlasUi.Deep, true));
        overview.AddChild(row);
    }

    private void Offer(string name, Action action, string? tooltip = null, bool continuesFit = false)
    {
        var button = BenchButton(name, action, true);
        button.ClipText = true;
        button.TooltipText = tooltip ?? name;
        button.CustomMinimumSize = new(0, 47);
        button.AddThemeFontSizeOverride("font_size", 16);
        actions.AddChild(button);
        offer = (button, continuesFit);
    }

    private static string Location(AssemblyDesign design, Part part) =>
        part == design.Root ? "ПЛАТФОРМА" : design.Towed(part.Id) ? "НА БУКСИРЕ" :
        design.InCargo(part.Id) ? "ГРУЗ" : design.OnBoard(part.Id) ? "НА БОРТУ" : "ВНЕ МАШИНЫ";

    private static string LinkText(AssemblyDesign design, Connection link) =>
        $"{WorkshopNames.Part(design, link.From)} / {link.FromPort} → {WorkshopNames.Part(design, link.To)} / {link.ToPort}";

    private static string MountAction(AssemblyDesign design, Part part, string verb) =>
        part.Mount != "deck" ? $"{verb} на крепление" :
        PartSkin.SideDeck(design.Get(part.Parent!), design.PortOf(part.Parent!, part.Mount))
            ? $"{verb} на боковую площадку" : $"{verb} на площадку";

    private void Overview()
    {
        actions.Visible = card.Visible = !editor.Visible;
        if (!editor.Visible) RenderPartOverview();
        RefreshCopy();
    }

    private void RenderPartOverview()
    {
        foreach (var parent in new Container[] { overview, actions })
            foreach (Node child in parent.GetChildren())
            {
                parent.RemoveChild(child);
                child.QueueFree();
            }
        card.ScrollVertical = 0;
        var state = trial?.Report ?? report;
        var design = state.Design;
        var part = design.Get(selected);
        bool canSavePart = trial == null && part != design.Root;
        card.Size = new(304, canSavePart ? 350 : 390);
        string label = trial == null ? Location(design, part) : $"ПРИМЕРКА  /  {Location(design, part)}";
        overview.AddChild(AtlasUi.Text($"{label}  ·  {Kg(part.Profile.MassKg)}", 13, AtlasUi.Muted, true));
        var name = AtlasUi.Heading(WorkshopNames.Part(design, selected), 27);
        name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        overview.AddChild(name);

        if (part == design.Root) CardText("Съёмные модули и груз занимают часть запаса по массе.");
        else if (part.Parent == null) CardText("Входит в цену сборки, но не в массу машины.");
        else
        {
            string place = $"{WorkshopNames.Part(design, part.Parent)} / {WorkshopNames.Mount(design, part)}";
            CardText(design.Towed(selected) ? $"{place}. Машина тянет узел за собой." :
                design.InCargo(selected) ? $"{place}. Перевозится как груз и не даёт машине функций." :
                design.OnBoard(selected) ? place : $"{place}. Закреплён на выносном узле.");
        }

        if (trial != null && part.Profile.Kind == PartKind.Generator)
        {
            string Wire(AssemblyDesign d) => Outputs(d).Any() ? "Есть" : "Нет";
            MetricRow("Провод на выходе", Wire(design), Wire(Design));
        }
        else if (trial != null && part.Profile.Ports.Any(p => p.Services.Contains(Service.Power)))
        {
            string Supply(WorkshopAssessment s) => s.Problem != null ? "—" : s.Supplied.Contains(selected) ? "Есть" : "Нет";
            MetricRow("Питание", Supply(state), Supply(report));
        }
        if (state.Problem != null)
            CardText("Версию пока нельзя сохранить. " + WorkshopNames.Reason(design, state.Problem), invalid: true);

        if (trial != null)
        {
            foreach (var lost in state.LostFrom(Design)) CardText($"Разрыв · {NameOf(lost.Service)}\n{LinkText(Design, lost)}", true);
            foreach (var link in design.Connections.Except(Design.Connections))
                CardText($"{NameOf(link.Service)} · {LinkText(design, link)}");
        }
        else if (view.Layer is { } layer && layer != Service.Mount) LinkActions(layer);
        else MountActions();

        DescribeFunctions(state, part);
        if (trial != null)
        {
            Offer(part.Parent != null && Current.Parent == null
                ? MountAction(design, part, "Установить") : "Применить изменение", AcceptTrial);
            actions.AddChild(BenchButton("Отменить примерку", CancelTrial));
            return;
        }

        var row = new HBoxContainer();
        var edit = BenchButton("Настроить узел", () => Details());
        edit.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(edit);
        if (canSavePart)
        {
            var remove = BenchButton("Удалить", RemovePart);
            AtlasUi.Paint(remove, AtlasAction.Danger);
            remove.CustomMinimumSize = new(96, 34);
            row.AddChild(remove);
        }
        actions.AddChild(row);
        if (canSavePart)
        {
            var save = BenchButton("Сохранить как комплектующее", SavePart);
            AtlasUi.Paint(save, AtlasAction.Link);
            actions.AddChild(save);
        }
    }

    private static string NameOf(FunctionKind function) => function switch
    {
        FunctionKind.Camera => "Наблюдение", FunctionKind.Controller => "Контроллер",
        FunctionKind.Drive => "Движение", FunctionKind.Radio => "Связь",
        FunctionKind.Mechanics => "Механика", _ => "Нагрузка"
    };

    private IEnumerable<Connection> Outputs(AssemblyDesign design) =>
        design.Connections.Where(c => c.Service == Service.Power && c.From == selected);

    private static int ChargeLimit(Part battery, Build build) =>
        (battery.Profile.Power ?? PowerProfile.Standard(PartKind.Battery, build.Assembly)).ChargeWatts;

    private void DescribeGenerator(WorkshopAssessment state, PowerProfile power, Build build)
    {
        var source = state.Sources.Single(s => s.Id == selected);
        var wires = Outputs(state.Design).ToArray();
        var blocked = wires.Select(c => state.Design.Get(c.To)).FirstOrDefault(p =>
            p.Profile.Kind == PartKind.Battery && ChargeLimit(p, build) == 0);
        string status;
        if (blocked != null)
        {
            string receiver = WorkshopNames.Part(state.Design, blocked.Id);
            string generator = source.FuelMl == 0 ? "Нет топлива." :
                wires.Length == 1 ? "Генератор подключён." : $"Выходных проводов · {wires.Length}.";
            status = $"{generator} {receiver} не принимает заряд (0 Вт).";
        }
        else if (source.FuelMl == 0)
            status = wires.Length == 0 ? "Нет провода и топлива. Задайте запас и подключите выход."
                : "Нет топлива. «Настроить узел» → «Питание».";
        else if (wires.Length == 0)
            status = !state.Design.Installed(selected) ? "Провод не подключён." : "Нет провода. Крепление не передаёт ток. Подключите выход.";
        else if (!source.Running) status = "Генератор не готов.";
        else status = wires.All(c => state.Design.Get(c.To).Profile.Kind == PartKind.Battery)
            ? "Готов. Отдача зависит от нагрузки и заряда батареи."
            : "Готов. Отдача зависит от нагрузки.";

        if (trial == null && wires.Length != 0 && blocked == null)
            status = wires.Length == 1 ? $"Провод → {WorkshopNames.Part(state.Design, wires[0].To)}. {status}"
                : $"Выходных проводов · {wires.Length}. {status}";
        var info = CardText($"В сборке · {source.FuelMl:G29} мл топлива · до {power.OutputWatts} Вт\n{status}", !source.Running || blocked != null);
        info.MouseFilter = MouseFilterEnum.Pass;
        info.TooltipText = "В сценарии начальный запас топлива может отличаться от запаса в сборке. " +
            "Указан предел мощности генератора. Фактическая отдача зависит от потребителей и ограничений линии.";
    }

    private void DescribeFunctions(WorkshopAssessment state, Part part)
    {
        if (part.Profile is { Functions.Length: 0, Suppression: null, Kind: not PartKind.Platform } &&
            Enum.GetValues<FunctionKind>().Any(f => AssemblyDesign.Supports(part.Profile.Kind, f)))
            CardText("Функции не выбраны. «Настроить узел» → «Функции и управление».");
        if (state.Problem != null) return;
        var build = trial?.Build ?? draft;
        var power = part.Profile.Power ?? PowerProfile.Standard(part.Profile.Kind, build.Assembly);
        if (part.Profile.Kind == PartKind.Generator) DescribeGenerator(state, power, build);
        if (part.Profile.Kind == PartKind.Battery)
        {
            var source = state.Sources.Single(s => s.Id == selected);
            MetricRow("Штатный запас", $"{source.EnergyUj / 1_000_000m:G29} Дж");
            MetricRow("Выход", $"до {power.OutputWatts} Вт");
            if (power.ChargeWatts == 0) CardText("Батарея не принимает заряд (0 Вт).", true);
            else MetricRow("Зарядка", $"до {power.ChargeWatts} Вт");
            if (!Outputs(state.Design).Any()) CardText("Без выходного провода не питает другие узлы.");
        }
        if (part == state.Design.Root || part.Profile.Functions.Length != 0)
            overview.AddChild(AtlasUi.Text("ШТАТНЫЕ ЗАПАСЫ · БЕЗ ПОВРЕЖДЕНИЙ", 13, AtlasUi.Muted, true));
        foreach (var function in state.Functions)
        {
            var old = report.Functions.FirstOrDefault(f => f.Part == function.Part &&
                f.Function == function.Function && f.Load == function.Load);
            bool changed = trial != null && old?.Problem != function.Problem;
            if (selected != function.Part && selected != state.Design.Root.Id && !changed) continue;
            string name = function.Load ?? NameOf(function.Function);
            if (selected != function.Part)
            {
                var owner = WorkshopNames.Part(state.Design, function.Part);
                if (owner != name) name = $"{owner} · {name}";
            }
            string was = changed && old != null ? (old?.Problem ?? "доступно") + " → " : "";
            CardText($"{name} · {was}{function.Problem ?? "доступно"}", function.Problem != null);
        }
        if (part.Profile.Functions.Contains(FunctionKind.Camera))
        {
            foreach (var sensor in build.Sensors.Where(s => build.SensorPart(s) == selected))
            {
                string limit = sensor.RadioFix == RadioFix.None ? " · без координат" :
                    sensor.BearingOnly || sensor.RadioFix == RadioFix.Bearing ? " · только направление" : "";
                MetricRow(NameOf(sensor.Channel) + limit, $"до {Amount(sensor.RangeM ?? build.Camera.RangeMeters)} м");
            }
            MetricRow("На снимок", $"{build.Assembly.SampleUj / 1_000_000m:G29} Дж");
            CardText("С расстоянием сигнал слабеет. Обнаружение зависит от условий.");
        }
        if (power.DemandWatts > 0) MetricRow("Потребление", $"{power.DemandWatts} Вт");
    }

    private static List<(string Name, AssemblyDesign Design)> MountChoices(AssemblyDesign design, Part part,
        out string? blocked)
    {
        var choices = new List<(string Name, AssemblyDesign Design)>();
        blocked = null;
        foreach (var parent in design.Parts.Where(p => p.Id != part.Id))
            foreach (var port in parent.Profile.Ports)
            {
                if (port.Direction == PortDirection.In || !port.Services.Contains(Service.Mount) ||
                    parent.Id == part.Parent && port.Id == part.Mount ||
                    !part.Profile.Ports.Any(p => p.Direction != PortDirection.Out &&
                        p.Mode == port.Mode && p.Services.Contains(Service.Mount))) continue;
                try
                {
                    var moved = design.Move(part.Id, parent.Id, port.Id, default, part.Cargo);
                    choices.Add(($"{WorkshopNames.Part(design, parent.Id)} / {WorkshopNames.Mount(parent, port)}", moved));
                }
                catch (ArgumentException error) { blocked ??= error.Message; }
            }
        return choices;
    }

    private void MountActions()
    {
        if (Current == Design.Root)
        {
            Offer(view.Layer == Service.Mount ? "Настроить крепления" : "Показать крепления",
                () => { if (view.Layer == Service.Mount) Details(2); else view.ShowLayer(Service.Mount); });
            return;
        }

        bool camera = Current.Profile.Functions.Contains(FunctionKind.Camera);
        int channel = -1;
        if (camera)
        {
            bool sole = Design.Providers(FunctionKind.Camera).Count() == 1;
            channel = Array.FindIndex(draft.Sensors, s => s != null && (s.Part == selected || s.Part == null && sole));
            if (channel < 0)
            {
                int freeChannel = Array.FindIndex(draft.Sensors, s => s?.Part == null);
                CardText("Назначьте каждой камере канал наблюдения. Выберите устройство по имени.");
                overview.AddChild(BenchButton("Каналы наблюдения", () =>
                    Details(channel: freeChannel < 0 ? draft.Sensors.Length : freeChannel)));
            }
        }

        bool removable = Current.Parent == null ||
            !Design.Included.Contains(selected) && Design.PortOf(Current.Parent, Current.Mount!).Releasable;
        if (removable && (Current.Parent == null || view.Layer == Service.Mount))
        {
            var choices = MountChoices(Design, Current, out var blocked);
            if (choices.Count != 0)
            {
                var where = Choice(choices.Select(c => c.Name));
                overview.AddChild(where);
                string caption = choices.Count == 1
                    ? MountAction(choices[0].Design, choices[0].Design.Get(selected), "Примерить") : "Примерить на крепление";
                Offer(caption, () => Preview(draft with { Design = choices[where.Selected].Design }),
                    continuesFit: Current.Parent == null);
            }
            else CardText(blocked == null ? "Нет другого совместимого крепления. Проверьте точки и типы стыковки." :
                WorkshopNames.Reason(Design, blocked), true);
        }
        if (Current.Parent != null && removable)
            overview.AddChild(BenchButton("Снять с крепления", () =>
                Preview(draft with { Design = Design.Move(selected, null, null, LoosePosition(Current.Profile)) })));
        if (actions.GetChildCount() > 0) return;
        if (view.Layer == Service.Mount)
        {
            if (!removable) CardText("Постоянная часть. Проверьте опорную комплектацию и разъёмность крепления.");
            Offer("Задать положение", () => Details(1));
            return;
        }
        var controller = Design.Owner(FunctionKind.Controller);
        if (report.Problem != null) Offer("Проверить параметры", () => Details());
        else if (ChargingPreview() is { } next)
            Offer("Примерить провод к батарее", () =>
            {
                view.ShowLayer(Service.Power);
                Preview(next);
            }, LinkText(Design, next.Design.Connections[^1]), continuesFit: true);
        else if (Current.Profile.Ports.Any(p => p.Services.Contains(Service.Power)) && !report.Supplied.Contains(selected))
            Offer("Проверить питание", () => view.ShowLayer(Service.Power), continuesFit: true);
        else if (controller != null && Current.Profile.Functions.Length > 0 &&
            !Design.Linked(controller.Id, selected, Service.Control))
            Offer("Проверить управление", () => view.ShowLayer(Service.Control), continuesFit: true);
        else if (camera && channel >= 0 && controller != null && Design.Linked(selected, controller.Id, Service.Data))
            Offer("Каналы наблюдения", () => Details(channel: channel));
        else if (camera || Current.Profile.Functions.Contains(FunctionKind.Radio))
            Offer("Показать данные", () => view.ShowLayer(Service.Data),
                continuesFit: SelectedIssue != null);
        else if (Current.Profile.Kind is PartKind.Battery or PartKind.Generator)
            Offer("Показать питание", () => view.ShowLayer(Service.Power));
        else Offer("Показать крепления", () => view.ShowLayer(Service.Mount));
    }

    private Build? ChargingPreview()
    {
        if (Current.Profile.Kind != PartKind.Generator || !Design.Installed(selected) || Outputs(Design).Any() ||
            report.Sources.Single(s => s.Id == selected).FuelMl == 0) return null;

        // Never choose between batteries from the assembly overview. The power layer
        // still lets the player inspect alternatives and set the exact ports.
        var batteries = Design.Parts.Where(p => p.Profile.Kind == PartKind.Battery && Design.Installed(p.Id) &&
            ChargeLimit(p, draft) > 0)
            .Take(2).ToArray();
        if (batteries.Length != 1) return null;
        try { return WorkshopAssessment.ProposeLink(draft, selected, batteries[0].Id, Service.Power); }
        catch (ArgumentException) { return null; }
    }

    private void LinkActions(Service service)
    {
        string? blocked = null;
        var links = Design.Connections.Where(c => c.Service == service && (c.From == selected || c.To == selected)).ToArray();
        foreach (var link in links) CardText(LinkText(Design, link));
        var controller = Design.Owner(FunctionKind.Controller);
        if (service == Service.Power && Current.Profile.Kind == PartKind.Generator)
        {
            if (links.Length == 0)
                foreach (var battery in Design.Parts.Where(p => p.Profile.Kind == PartKind.Battery))
                    if (OfferLink(selected, battery.Id, "Подключить к батарее")) return;
        }
        else if (service == Service.Power && !report.Supplied.Contains(selected) && !links.Any(c => c.To == selected))
        {
            foreach (var source in Design.Parts.Where(p => p.Profile.Kind is PartKind.Battery or PartKind.Generator))
                if (source.Id != selected && OfferLink(source.Id, selected, $"Подключить · {PartName(source.Id)}")) return;
        }
        else if (controller != null && controller.Id != selected && Current.Profile.Functions.Length != 0)
        {
            if (service == Service.Control && !Design.Linked(controller.Id, selected, service) &&
                OfferLink(controller.Id, selected, "Подключить управление")) return;
            if (service == Service.Data)
            {
                if (!Design.Linked(selected, controller.Id, service) &&
                    OfferLink(selected, controller.Id, "Передавать на контроллер")) return;
                if (Current.Profile.Functions.Contains(FunctionKind.Radio) && !Design.Linked(controller.Id, selected, service) &&
                    OfferLink(controller.Id, selected, "Подключить телеметрию")) return;
            }
        }
        if (links.Length == 0) CardText(blocked ?? "У этого узла нет соединений на выбранном слое.", blocked != null);
        Offer("Настроить соединения", () => Details(3));

        bool OfferLink(string source, string target, string label)
        {
            Build next;
            try { next = WorkshopAssessment.ProposeLink(draft, source, target, service); }
            catch (ArgumentException error)
            {
                blocked ??= WorkshopNames.Reason(Design, error.Message);
                return false;
            }
            CardText($"Можно соединить · {LinkText(Design, next.Design.Connections[^1])}");
            Offer(label, () => Preview(next), continuesFit: true);
            return true;
        }
    }
}
