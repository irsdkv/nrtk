using Godot;

namespace Nrtk;

public partial class Workshop
{
    private const string PartsFile = "parts-v1";
    private const string PartsSection = "КОНСТРУКТОР   /   МОИ КОМПЛЕКТУЮЩИЕ";

    private static PartCatalog ReadParts() =>
        LocalFile.Read(PartsFile) is { } json ? PartCatalog.Read(json) : new([]);

    private void SavePart()
    {
        if (!Clean()) return;
        var source = draft;
        string id = selected, name = Current.Profile.Name;
        ConfirmCopy(PartsSection, $"Сохранить «{name}»?",
            "Новая версия сохранит узел, его питание, каналы и нагрузки. Без вложенных частей и проводов. " +
            "Связь, движение и полёт задаются в сборке.", "Сохранить узел", () =>
            {
                var updated = ReadParts().Publish(source, id, name);
                LocalFile.Write(PartsFile, Scenario.Write(updated), json => PartCatalog.Read(json));
                Say($"Сохранена версия {updated.Parts[^1].Profile.Version} узла «{name}». Откройте «+ Модуль» → «Мои».");
            });
    }

    private bool DescribeFit(Build next, Action<string, Color, bool> note)
    {
        var design = next.Design;
        var part = design.Parts[^1];
        var state = WorkshopAssessment.Inspect(next);
        if (report.Problem == null && state.Problem == null)
            note(PreviewCost(() =>
            {
                var before = Prices.Quote(draft);
                var after = Prices.Quote(next);
                return $"Штатная цена сборки · {before.Total} → {after.Total} кр. ({after.Delta(before):+0;-0;0} кр.)";
            }), AtlasUi.Teal, true);
        else note(report.Problem != null
            ? "Нет расчёта цены. Исправьте ошибки в рабочей копии."
            : "Нет расчёта цены. Сборка с новым узлом не проходит проверку.", AtlasUi.Muted, false);

        if (state.Problem != null)
            note($"До сохранения версии · {WorkshopNames.Reason(design, state.Problem)}", AtlasUi.Rust, false);
        foreach (var problem in state.Functions.Where(f => f.Part == part.Id && f.Problem != null)
            .Select(f => f.Problem).Distinct())
            note($"Сразу после добавления · {problem}", AtlasUi.Rust, false);

        var choices = MountChoices(design, part, out var blocked);
        if (choices.Count == 0)
            note("Нет свободного совместимого крепления. " + (blocked == null
                ? "Проверьте тип стыковки." : WorkshopNames.Reason(design, blocked)), AtlasUi.Rust, true);
        else
        {
            note("Места для примерки", AtlasUi.Teal, true);
            foreach (var choice in choices)
            {
                var fit = choice.Design;
                string load = fit.OnBoard(part.Id) ? $"останется {Kg(fit.CapacityKg - fit.LoadKg)}" : "вне борта";
                note($"{choice.Name}  ·  {load}", AtlasUi.Ink, false);
            }
        }
        return state.Problem == null;
    }

    private static void DescribePart(PartProfile profile, PartSnapshot? snapshot, Build? receiver,
        Action<string, Color, bool> note)
    {
        void Line(string text) => note(text, AtlasUi.Ink, false);
        var power = profile.Power ?? (receiver == null ? null : PowerProfile.Standard(profile.Kind, receiver.Assembly));
        note("Для чего нужен узел", AtlasUi.Teal, true);
        PartPurpose(profile, Line);
        if (power != null)
        {
            if (power.OutputWatts > 0) Line($"Выход до {power.OutputWatts} Вт" +
                (profile.Kind == PartKind.Converter ? $"  ·  КПД {power.EfficiencyPercent} %" : ""));
            if (power.CapacityUj > 0) Line($"Запас {power.CapacityUj / 1e6:g} Дж  ·  " +
                (power.ChargeWatts == 0 ? "заряд не принимает" : $"приём до {power.ChargeWatts} Вт"));
            if (profile.Kind == PartKind.Generator) Line($"Топливо {power.FuelMl:g} мл");
            if (power.DemandWatts > 0) Line($"Потребление {power.DemandWatts} Вт");
        }
        if (profile.Joint is { } joint) Line($"Перемещает закреплённые части. Мощность привода · {joint.Watts:g} Вт");
        if (profile.Suppression is { } jammer)
            Line($"Подавление до {jammer.RadiusM:g} м · диапазон {jammer.Band}. Нужны установка и питание.");
        if (snapshot == null)
        {
            if (power == null) Line("Питание определяется настройками принимающей сборки.");
            if (profile.Functions.Contains(FunctionKind.Camera))
                Line("В разделе «Каналы наблюдения» проверьте привязку каналов и задайте хотя бы один для каждого датчика.");
            if (profile.Functions.Contains(FunctionKind.Payload))
                Line("В разделе «Игровая нагрузка» проверьте запас и укажите нагрузку для каждого устройства.");
        }
        else
        {
            foreach (var sensor in snapshot.Sensors)
            {
                Line($"{NameOf(sensor.Channel)} · до {sensor.RangeM:g} м · ошибка {sensor.ErrorM:g} м · диапазон {sensor.Band}");
                if (sensor.Channel == SensorChannel.Radio)
                    Line(sensor.RadioFix == RadioFix.None ? "Без определения положения" :
                        sensor.BearingOnly || sensor.RadioFix == RadioFix.Bearing ? "Только направление" : "Оценка положения");
            }
            foreach (var load in snapshot.Loads)
            {
                var delivery = load.Effect.Delivery;
                Line($"{load.Effect.Load.Name}  ·  {load.Charges} шт.  ·  {load.ShotUj / 1e6:g} Дж за применение");
                if (delivery.Mode == DeliveryMode.SingleUse) note("Одноразовый носитель", AtlasUi.Rust, true);
                if (delivery.Mode == DeliveryMode.Drop)
                    note($"Для сброса закрепите съёмные грузы без вложений на «{WorkshopNames.Mount(delivery.ReleaseMount!)}» напрямую или через выдвижной узел. " +
                        $"Нужно грузов · {load.Charges}. Грузы добавьте отдельно.", AtlasUi.Rust, true);
            }
            if (receiver == null) Line("Копируется только этот узел с его настройками, без проводов и вложенных частей.");
            Line("Связь, движение, полёт, навигация и расход энергии на наблюдение остаются у принимающей сборки.");
        }
        note("Габариты и разъёмы", AtlasUi.Teal, true);
        Line($"{NameOf(profile.Kind)}  ·  {Amount(profile.LengthM)} × {Amount(profile.WidthM)} × {Amount(profile.HeightM)} м");
        var services = profile.Ports.SelectMany(p => p.Services).Distinct().Select(NameOf).ToArray();
        Line(services.Length == 0 ? "Нет разъёмов и креплений." : "На узле  ·  " + string.Join(", ", services));
        if (profile.Functions.Length > 0)
            Line("Функции  ·  " + string.Join(", ", profile.Functions.Select(NameOf)));
    }

    private static void PartPurpose(PartProfile profile, Action<string> line)
    {
        switch (profile.Kind)
        {
            case PartKind.Battery:
                line("Запасает энергию. Соедините выход с потребителем на слое «Питание».");
                break;
            case PartKind.Generator:
                line("Преобразует топливо в энергию. Может питать машину по проводу и вне борта.");
                break;
            case PartKind.Converter:
                line("Передаёт питание от источника потребителю. На слое «Питание» подключите источник ко входу, а потребителя к выходу.");
                break;
            case PartKind.Module:
                line("Один корпус для одной или нескольких функций.");
                break;
            case PartKind.Cargo:
                line("Перевозится как груз. После установки на борту занимает часть запаса по массе.");
                break;
        }
        bool controller = profile.Functions.Contains(FunctionKind.Controller);
        if (controller) line("Управляет устройствами. Нужны питание и линии управления к устройствам.");
        if (!controller && (profile.Functions.Length > 0 || profile.Joint != null))
            line("Подведите питание от источника и управление от контроллера.");
        if (!controller && profile.Functions.Contains(FunctionKind.Camera))
            line("На слое «Данные» передайте наблюдения от датчика к контроллеру.");
        if (!controller && profile.Functions.Contains(FunctionKind.Radio))
            line("Для команд нужны данные от радиостанции к контроллеру. Для телеметрии — в обратную сторону.");
        if (profile.Functions.Contains(FunctionKind.Payload)) line("Применяет игровую нагрузку. Проверьте запас зарядов.");
        if (profile.Functions.Contains(FunctionKind.Drive)) line("Приводит машину в движение. Скорость задаётся в сборке.");
        if (profile.Functions.Length == 0 && profile.Suppression == null &&
            Enum.GetValues<FunctionKind>().Any(f => AssemblyDesign.Supports(profile.Kind, f)))
            line("Функции не выбраны. Настройте их в разделе «Функции и управление».");
    }
}
