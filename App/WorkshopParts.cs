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

    private void DescribeFit(Build next, Action<string, Color, bool> note)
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
                string load = fit.OnBoard(part.Id) ? $"запас {Kg(fit.CapacityKg - fit.LoadKg)}" : "вне борта";
                note($"{choice.Name}  ·  {load}", AtlasUi.Ink, false);
            }
        }
        if (state.Problem != null)
            note($"До сохранения версии · {WorkshopNames.Reason(design, state.Problem)}", AtlasUi.Rust, false);
        else
            foreach (var device in state.Functions.Where(f => f.Part == part.Id && f.Problem != null))
                note($"Без подключения · {device.Problem}", AtlasUi.Rust, false);
    }

    private static void DescribePart(PartProfile profile, PartSnapshot? snapshot, Action<string, Color, bool> note)
    {
        void Line(string text) => note(text, AtlasUi.Ink, false);
        note(snapshot == null ? "Типовой узел" : $"Параметры узла  ·  в. {profile.Version}", AtlasUi.Teal, true);
        Line($"{NameOf(profile.Kind)}  ·  {Amount(profile.LengthM)} × {Amount(profile.WidthM)} × {Amount(profile.HeightM)} м");
        var services = profile.Ports.SelectMany(p => p.Services).Distinct().Select(NameOf).ToArray();
        Line(services.Length == 0 ? "Нет разъёмов и креплений." : "Подключения  ·  " + string.Join(", ", services));
        if (profile.Functions.Length > 0)
            Line("Функции  ·  " + string.Join(", ", profile.Functions.Select(NameOf)));
        else if (profile.Suppression == null && Enum.GetValues<FunctionKind>().Any(f => AssemblyDesign.Supports(profile.Kind, f)))
            Line("Функции не выбраны. Настройте их в разделе «Функции и управление».");
        if (profile.Power is { } power)
        {
            if (power.OutputWatts > 0) Line($"Выход до {power.OutputWatts} Вт");
            if (power.CapacityUj > 0) Line($"Энергия {power.CapacityUj / 1e6:g} Дж");
            if (power.FuelMl > 0) Line($"Топливо {power.FuelMl:g} мл");
            if (power.DemandWatts > 0) Line($"Потребление {power.DemandWatts} Вт");
        }
        if (profile.Joint is { } joint) Line($"Привод механизма · {joint.Watts:g} Вт");
        if (profile.Suppression is { } jammer) Line($"Подавление до {jammer.RadiusM:g} м · диапазон {jammer.Band}");
        if (snapshot == null)
        {
            Line("Используются параметры питания по умолчанию для этой сборки.");
            if (profile.Kind == PartKind.Camera)
                Line("В разделе «Каналы наблюдения» проверьте привязку каналов и задайте хотя бы один для каждого датчика.");
            if (profile.Kind == PartKind.Payload)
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
                    note($"Для сброса закрепите съёмные грузы без вложений на «{delivery.ReleaseMount}» напрямую или через выдвижной узел. " +
                        $"Нужно грузов · {load.Charges}. Грузы добавьте отдельно.", AtlasUi.Rust, true);
            }
            Line("Копия не включает провода и вложенные части.");
        }
        note("Параметры машины", AtlasUi.Teal, true);
        Line("Связь, движение, полёт, навигация и расход энергии на наблюдение остаются у принимающей сборки.");
    }
}
