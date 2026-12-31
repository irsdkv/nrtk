namespace Nrtk;

internal static partial class EquipmentGuide
{
    // The caller supplies only the drawing authorized for the current viewer.
    // In a player HUD that is the known initial equipment, not live world truth.
    public static string LiveUse(MapDrawing? drawing, bool compact = false)
    {
        if (drawing == null) return "Тип машины пока неизвестен.";
        var tools = BriefTools(drawing).Take(3).ToArray();
        string identity = BriefPlatform(drawing) + (tools.Length > 0 ? " с " + JoinTools(tools) : "") + ".";
        var kinds = drawing.PayloadKinds;
        bool Has(MapPayloadKind kind) => (kinds & kind) != 0;
        bool heat = drawing.Channels.Contains(SensorChannel.Heat);
        bool jammer = drawing.Parts.Any(p => p.Installed && p.Suppression);
        string use = Has(MapPayloadKind.SingleUse) ? "Применение заряда расходует весь аппарат." :
            Has(MapPayloadKind.Drop) ? "Перевозит и сбрасывает отдельные заряды." :
            Has(MapPayloadKind.Clearance) ? "Расчищает препятствия рядом с машиной." :
            Has(MapPayloadKind.Light) ? "На время освещает участок для обычных камер." :
            Has(MapPayloadKind.Obscurant) ? "Создаёт временную завесу на выбранном участке." :
            Has(MapPayloadKind.Area) ? "Поддерживает отряд зарядами с действием по площади." :
            Has(MapPayloadKind.Point) ? heat
                ? "Подходит для огневой поддержки и наблюдения при слабом свете."
                : "Подходит для точечной огневой поддержки отряда." :
            jammer ? drawing.Channels.Length > 0
                ? "Помогает наблюдать за участком и создавать радиопомехи."
                : "Может создавать радиопомехи поблизости." :
            drawing.RemoteParts.Length > 0 ? "Позволяет разворачивать и переключать выносные узлы связи." :
            drawing.Parts.Any(p => p.Cargo && (OnBoard(drawing, p) || p.Towed)) ? "Перевозит включённый в сборку груз." :
            heat ? "Помогает находить цели при слабом свете." :
            drawing.Channels.Contains(SensorChannel.Radio) ? "Замечает радиопередачи поблизости." :
            drawing.Channels.Contains(SensorChannel.Sound) ? "Помогает замечать источники звука." :
            drawing.Channels.Contains(SensorChannel.Vibration) ? "Помогает замечать источники вибрации." :
            drawing.Channels.Length > 0 ? drawing.Hover ? "Может зависнуть над участком для наблюдения." :
                drawing.Wing ? "Может облететь участок для наблюдения." : "Помогает осматривать участок." :
            Equipped(drawing, FunctionKind.Drive) ? "Подвижная платформа для установленного оборудования." :
            Equipped(drawing, FunctionKind.Radio) ? "Обменивается сообщениями через настроенные соединения." :
            "Платформа для установленного оборудования.";
        return compact ? BriefPlatform(drawing) + ": " + char.ToLowerInvariant(use[0]) + use[1..] : identity + " " + use;
    }
}
