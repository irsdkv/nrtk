using Godot;

namespace Nrtk;

public partial class Workshop
{
    private int networkTab;
    private string? stationId, networkPart;

    private void OpenNetwork()
    {
        networkTab = 0;
        ShowPlanDetails(0, 10);
    }

    private void OpenService()
    {
        if (person == "") person = null;
        communicationTab = 3;
        ShowPlanDetails(4);
    }

    private void OpenStockRights()
    {
        if (person == "") person = null;
        rightsTab = 1;
        ShowPlanDetails(6);
    }

    private TerminalProfile[] ServicePorts()
    {
        var fleet = Fleet;
        return scenario.Terminals.Where(t => t.Station?.Side == Side || fleet.Contains(t.Vehicle))
            .OrderBy(t => t.Station == null).ToArray();
    }

    private void NeedWarehouse()
    {
        Note("Склад использует адрес сервиса стороны. Для него нужен терминал, а для выдачи — отдельное разрешение.");
        if (ServicePorts().Length == 0)
            form.AddChild(Act("Настроить станцию для склада", OpenNetwork));
        else form.AddChild(Act("Создать сервис для склада", OpenService));
    }

    private void NetworkSetup()
    {
        if (scenario.Terminals.Length == 0)
        {
            Scenario expanded;
            try { expanded = scenario.ExplicitNetwork(ReadyBuilds); }
            catch (Exception error) { Note(LocalFile.Explain(error)); return; }
            if (expanded.Terminals.Length != 0)
            {
                Note($"Сеть обеих сторон задана по составу. Терминалов — {expanded.Terminals.Length}, направлений — {expanded.Links.Length}.");
                Note("При переходе сохранятся текущие станции и каналы обеих сторон. Смена машины или оператора больше не перестраивает сеть. Станции останутся на месте. Переход можно отменить как одну правку.");
                form.AddChild(Act("Сохранить сеть обеих сторон для редактирования", () => UpdatePlan(expanded)));
                return;
            }
            Note("Автоматическая сеть пуста. Добавьте первую станцию или терминал, чтобы задать сеть обеих сторон вручную.");
        }
        (string Name, Action Draw)[] pages =
        [
            ("Станции", StationForm), ("Терминалы техники", DeviceForm),
            ("Ресурсы передачи", TransmissionResources), ("Направления", ChannelForm)
        ];
        Labeled($"Сеть · {TeamPresentation.Name(Side)}", Navigate("NetworkSection", pages.Select(p => p.Name), networkTab, i => networkTab = i));
        pages[networkTab].Draw();
    }

    private void StationForm()
    {
        var stations = Stations(Side);
        var node = stations.FirstOrDefault(t => t.Id == stationId) ?? (stationId == "" ? null : stations.FirstOrDefault());
        Labeled("Станция", Navigate("Station", [.. stations.Select(t => t.Id), "+ Новая станция"],
            node == null ? stations.Length : Array.IndexOf(stations, node),
            i => stationId = i == stations.Length ? "" : stations[i].Id));
        if (stations.Length != 0)
        {
            var row = Row();
            row.AddChild(Act("Назначить оператора", () => ShowPlanDetails(1)));
            row.AddChild(Act("Сервис и склад", OpenService));
        }
        var name = node == null ? Entry("Имя станции", "") : null;
        var current = node?.Station;
        var signature = current?.Signature ?? new();
        var point = Coordinates(current == null ? null : new(current.Position.X, current.Position.Y));
        var height = NumericEntry("Высота Z, м", (current?.Position.Z ?? 1).ToString());
        var available = YesNo("Включена", current?.Available ?? true);
        var energy = NumericEntry("Энергия, Дж", ((current?.EnergyUj ?? 1_000_000_000_000) / 1_000_000m).ToString());
        var band = NumericEntry("Диапазон", signature.Band.ToString());
        var range = NumericEntry("Дальность, м", signature.RangeM?.ToString() ?? "");
        var signal = NumericEntry("Радиосигнал · 0–1", signature.Radio.ToString());
        var resistance = NumericEntry("Устойчивость · 0–1", signature.Resistance.ToString());
        Note("Диапазоны должны совпадать. Пустая дальность не ограничивает передачу по расстоянию. Отключение или разряд станции прерывает обмен.");
        var fields = TerminalFields(node, 8192);
        readPlan = () =>
        {
            string id = node?.Id ?? name!.Text.Trim();
            if (point() is not { } at) throw new InvalidDataException("Укажите обе координаты станции.");
            var profile = new StationProfile(new(at.X, at.Y, Parse<double>(height.Text, "Высота"), current?.Position.Yaw ?? 0),
                Side, signature with
                {
                    Band = Parse<int>(band.Text, "Диапазон"), Radio = Parse<double>(signal.Text, "Радиосигнал"),
                    Resistance = Parse<double>(resistance.Text, "Устойчивость"),
                    RangeM = string.IsNullOrWhiteSpace(range.Text) ? null : Parse<double>(range.Text, "Дальность")
                }, Micros(energy, "Энергия"), available.Selected == 1);
            var next = scenario.PutTerminal(node, fields() with { Id = id, Station = profile });
            stationId = id;
            UpdatePlan(next);
        };
    }

    private void DeviceForm()
    {
        if (PickVehicle(false) is not { } v) return;
        var build = ReadyBuilds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version);
        if (build == null) { Note("Выберите доступную версию в «Состав и размещение»."); return; }
        var design = build.Design;
        string? radio = design.Owner(FunctionKind.Radio)?.Id;
        string? controller = design.Owner(FunctionKind.Controller)?.Id;
        var parts = design.Parts.Where(p => p.Profile.Kind is PartKind.Radio or PartKind.Controller or PartKind.Module &&
            (p.Id == radio || design.Connections.Any(c => c.To == p.Id && c.Service == Service.Power)))
            .OrderByDescending(p => p.Id == radio).ToArray();
        if (parts.Length == 0) { Note("В этой сборке нет устройств для подключения."); return; }
        TerminalProfile? Bound(string id) => scenario.Terminals.FirstOrDefault(t => t.Vehicle == v.Vehicle && t.Part == id);
        int index = Math.Max(0, Array.FindIndex(parts, p => p.Id == networkPart));
        Labeled("Устройство", Navigate("TerminalPart", parts.Select(p =>
            $"{WorkshopNames.Part(design, p.Id)} · {Bound(p.Id)?.Id ?? "без терминала"}"), index, i => networkPart = parts[i].Id));
        string part = parts[index].Id;
        var node = Bound(part);
        if (build.RemoteNodes is { } kit)
        {
            var missing = kit.Parts.Where(id => Bound(id) == null).Select(id => WorkshopNames.Part(design, id)).ToArray();
            if (missing.Length > 0) Note($"Для запуска нужны терминалы всех выносных узлов. Остались — {string.Join(", ", missing)}.");
            Note("Адрес машины назначьте контроллеру. На выносных узлах разрешите ретрансляцию для передачи по проводам и радио.");
        }
        var name = node == null ? Entry("Имя терминала", $"{v.Vehicle}/{part}") : null;
        var owner = scenario.Terminals.FirstOrDefault(t => t.Addresses?.Contains(v.Vehicle) == true);
        var connect = part == radio || part == controller ? YesNo("Адрес машины и борта",
            owner == null ? node == null && (part == radio || build.RemoteNodes != null) : owner == node) : null;
        if (connect != null) Note($"Адрес машины и её бортовых акторов — {owner?.Id ?? "не назначен"}. «Да» переносит их сюда. Назначения управления сохраняются.");
        var fields = TerminalFields(node, build.Radio.QueueBytes, part == radio ? build.Assembly.TransmitWatts : null,
            build.RemoteNodes?.Parts.Contains(part) == true);
        readPlan = () =>
        {
            var next = fields() with { Id = node?.Id ?? name!.Text.Trim(), Vehicle = v.Vehicle, Part = part };
            bool? move = connect == null || (connect.Selected == 1) == (node != null && owner == node)
                ? null : connect.Selected == 1;
            UpdatePlan(scenario.PutTerminal(node, next, move));
        };
    }

    private Func<TerminalProfile> TerminalFields(TerminalProfile? node, int capacity, int? builtInWatts = null, bool relayDefault = false)
    {
        if (node != null)
        {
            string addresses = node.Addresses is { Length: > 0 } list ? string.Join(", ", list) : "нет";
            Note($"Адреса — {addresses}. Удаление терминала отключит их от сети.");
            form.AddChild(Removal("Удалить терминал и отключить его адреса", () => UpdatePlan(scenario.RemoveTerminal(node))));
        }
        var relay = YesNo("Ретрансляция", node?.Relay ?? relayDefault);
        var queue = NumericEntry("Очередь, байт", (node?.QueueBytes ?? capacity).ToString());
        var watts = builtInWatts == null ? NumericEntry("Передача, Вт", (node?.TransmitWatts ?? 2).ToString()) : null;
        if (builtInWatts != null) Note($"Встроенная радиостанция расходует при передаче {builtInWatts} Вт по профилю сборки.");
        Note("Ретрансляция разрешает проход чужих сообщений через терминал. Каждая следующая передача занимает канал, расходует энергию и требует места в очереди.");
        return () => new(node?.Id ?? "", "", "", Parse<int>(queue.Text, "Очередь"), relay.Selected == 1, node?.Addresses,
            TransmitWatts: watts == null ? node?.TransmitWatts ?? builtInWatts!.Value : Parse<int>(watts.Text, "Передача"));
    }
}
