using System.Text.Json;

namespace Nrtk;

internal sealed class TerraProgramTools : ITerraToolModule
{
    private const string OrderSchema = """
        {"type":"object","properties":{"recipient":{"type":"string"},"id":{"type":"string"},"revision":{"type":"integer","minimum":1},"priority":{"type":"integer"},"program":{"$ref":"#/$defs/program"}},"required":["recipient","id","revision","program"],"additionalProperties":false,
        "$defs":{"point":{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}},"required":["x","y"],"additionalProperties":false},
        "program":{"type":"object","properties":{"kind":{"type":"string","enum":["Move","Patrol","HoldArea","Follow","Stop","TakeOff","Land","Observe","Configure","FireMode","UsePayload","CarryCargo","Tow","Mechanism","CarrierOperation","Relay","Service","Supply","DeliverFlag","EscortFlag"]},"vehicle":{"type":"string"},"destination":{"$ref":"#/$defs/point"},"route":{"type":"array","items":{"$ref":"#/$defs/point"}},"returnRoute":{"type":"array","items":{"$ref":"#/$defs/point"}},"radiusM":{"type":"number","exclusiveMinimum":0},"repeat":{"type":"boolean"},"targetVehicle":{"type":"string"},"part":{"type":"string"},"load":{"type":"string"},"enabled":{"type":"boolean"},"targetZ":{"type":"number"},"altitudeM":{"type":"number"},"untilUs":{"type":"integer","minimum":0},"fire":{"type":"string","enum":["Forbidden","Visible","LargestKnown","MostDamagedKnown","Shared"]},"sharedFallback":{"type":"string","enum":["Forbidden","Visible","LargestKnown","MostDamagedKnown"]},
        "flight":{"type":"object","properties":{"mode":{"type":"string","enum":["Hover","Wing"]},"speed":{"type":"number","minimum":0},"climb":{"type":"number"},"launch":{"type":"string","enum":["None","Vertical","Runway","Guide","Release","Cancel","Receive"]},"receiveMount":{"type":"object","description":"Точный неизменённый дескриптор свободного совместимого крепления из capabilities: carrier, offset, maxMassKg, maxSizeM, cradle. Не создаёт координат, прав или оборудования.","properties":{"carrier":{"type":"string"},"offset":{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"},"z":{"type":"number"},"yaw":{"type":"number"}},"required":["x","y","z"],"additionalProperties":false},"maxMassKg":{"type":"number"},"maxSizeM":{"type":"number"},"cradle":{"type":"string"},"guide":{"type":"null"},"lengthM":{"type":"number","enum":[0]},"priority":{"type":"integer","enum":[0]}},"required":["carrier","offset","maxMassKg","maxSizeM","cradle"],"additionalProperties":false}},"required":["mode","speed","climb"],"additionalProperties":false},
        "mechanical":{"type":"object","properties":{"partId":{"type":"string"},"action":{"type":"string","enum":["Move","Release","Place","Cancel"]},"target":{"type":"number"}},"required":["partId","action"],"additionalProperties":false},
        "remote":{"type":"object","properties":{"part":{"type":"string"},"deploy":{"type":"boolean"}},"required":["part","deploy"],"additionalProperties":false},
        "stock":{"type":"object","properties":{"id":{"type":"string"},"warehouse":{"type":"string"},"item":{"type":"string"},"recipient":{"type":"string"},"quantity":{"type":"integer","minimum":1},"cancel":{"type":"boolean"},"workId":{"type":"string"},"change":{"type":"object","properties":{"revision":{"type":"integer","minimum":1},"workId":{"type":"string"},"worker":{"type":"string"}},"required":["revision","workId"],"additionalProperties":false},"withdrawReturn":{"type":"integer","minimum":1},"disconnect":{"type":"object","properties":{"revision":{"type":"integer","minimum":1},"connections":{"type":"string"}},"required":["revision","connections"],"additionalProperties":false},"repairSerial":{"type":"string"}},"required":["id","warehouse","item","recipient"],"additionalProperties":false},
        "reactions":{"type":"object","properties":{"enemy":{"type":"string","enum":["Continue","Stop","Cover"]},"coverSeconds":{"type":"number","minimum":0},"noCover":{"type":"string","enum":["Continue","Stop"]},"resume":{"type":"boolean"},"failure":{"type":"string","enum":["Wait","Stop","Fail"]}},"additionalProperties":false}},"required":["kind","vehicle"],"additionalProperties":false}}}
        """;

    public IReadOnlyList<TerraTool> Tools { get; } =
    [
        new("capabilities","Двадцать базовых шаблонов и применимость к известной сборке. vehicle необязателен. " +
            "Показывает функции, параметры, начало, завершение, реакции и ограничения; отсутствие оборудования отличается от неподтверждённой/временной готовности. " +
            "Движение и наблюдение совместимы; установка прибора не разрешает огонь.",
            TerraToolJson.Schema("""{"type":"object","properties":{"vehicle":{"type":"string"}},"additionalProperties":false}"""),Research:true),
        new("preview","Проверить типизированное поручение без отправки. Проверяет параметры и известные отправителю права. " +
            "Текущее право, назначение, физическая готовность и конфликт функций проверяются у получателя после доставки. " +
            "Неудачный новый приказ не вытесняет действующий. Пример: {recipient:\"оператор\",id:\"маршрут\",revision:1,program:{kind:\"Move\",vehicle:\"машина\",destination:{x:40,y:80}}}.",
            TerraToolJson.Schema(OrderSchema)),
        new("issue","Поставить или изменить поручение оператору. Требуются recipient,id,revision,program; priority=0. " +
            "Повтор того же содержания/id/revision идемпотентен. Новая редакция меняет только данное поручение. " +
            "Приоритет выше вытесняет конфликтующую функцию; при равенстве действует более поздняя выдача того же командира. " +
            "Запрос входит в решение, затем проходит реальную связь. staged не означает отправлено, доставлено или исполнено. " +
            "Передавайте явные программы; текст задачи не исполняется автоматом. Число запросов в решении не ограничено. EscortFlag: Route задаёт подход по порядку, затем следование; TargetVehicle выбирается из своего полученного доклада. Только сведения этого поручения о носителе, положении и времени поступают по обычной связи. Устаревание или потеря подбора вызывает запрос Stop и Failure; фактическая остановка требует доставки и допуска; Wait ждёт свежих данных. При Wait подтверждённая просроченная не выполненная команда допускает повтор после срока свежести оператора. Неизвестный исход разового действия не повторяется. Новый носитель требует нового приказа.",
            TerraToolJson.Schema(OrderSchema),Mutates:true),
        new("cancel","Отменить конкретное поручение новой редакцией: recipient,id,revision. " +
            "Старая редакция не возобновляет отменённую работу. Уже принятая машиной команда продолжает или заканчивает работу по правилам функции; " +
            "для физической остановки при необходимости выдайте Stop.",
            TerraToolJson.Schema("""{"type":"object","properties":{"recipient":{"type":"string"},"id":{"type":"string"},"revision":{"type":"integer","minimum":1}},"required":["recipient","id","revision"],"additionalProperties":false}"""),Mutates:true),
        new("orders","Личные поручения и подтверждения: Sent, доставка с DeliveredUs, допуск, Running, Completed/Impossible/Cancelled. " +
            "Подтверждение канала не означает исполнение. Возвращает только факты, полученные данным штабом, включая поздние ответы. " +
            "Неполученный ответ означает неизвестный результат; детальный путь доступен через events/changes.",
            TerraToolJson.Schema("""{"type":"object","properties":{},"additionalProperties":false}"""),Research:true)
    ];

    private sealed record CapabilityArgs(string? Vehicle = null);
    private sealed record CancelArgs(string Recipient,string Id,long Revision);

    public object Invoke(TerraToolContext context,string name,JsonElement args)
    {
        try
        {
            if (name == "capabilities")
            {
                var query = TerraToolJson.Get<CapabilityArgs>(args);
                return TerraToolJson.Success(query.Vehicle == null ? OperatorPrograms.Descriptions :
                    new { vehicle = query.Vehicle,equipment = context.View.OperatorEquipment.FirstOrDefault(e => e.Vehicle == query.Vehicle),
                        programs = OperatorPrograms.For(context.View,query.Vehicle) });
            }
            if (name == "orders") return TerraToolJson.Success(new
                { context.View.SentOperatorOrders,context.View.OperatorOrders,context.View.OperatorReports,
                    context.View.OperatorEscorts,
                    subordinateOrders = context.View.CommandReports.Where(r => r.Fact?.OperatorOrder != null || r.Fact?.OperatorStatus != null) });
            OperatorOrder order;
            if (name == "cancel")
            {
                var cancel = TerraToolJson.Get<CancelArgs>(args);
                order = new(cancel.Recipient,cancel.Id,cancel.Revision,Operation:OperatorOrderOperation.Cancel);
            }
            else if (name is "issue" or "preview") order = TerraToolJson.Get<OperatorOrder>(args);
            else return TerraToolJson.Error("unknown_tool","name","Неизвестный инструмент программы.","Откройте help.","help");
            if (context.Episode.PreviewOperatorOrder(context.Actor,order) is { } problem)
                return TerraToolJson.Error(problem.Code,problem.Field,problem.Message,problem.Suggestion,problem.Help);
            if (name == "preview") return TerraToolJson.Success(new { valid = true,admission = "Проверяется у получателя после доставки" });
            context.Stage(new() { OperatorOrder = order });
            return TerraToolJson.Success(new { staged = true,order.Id,order.Revision,order.Recipient });
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidOperationException)
        {
            return TerraToolJson.Error("invalid_program_request","parameters",ex.Message,
                "Проверьте обязательные поля и параметры выбранной программы.","help("+name+")");
        }
    }
}
