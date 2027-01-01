using System.Text.Json;

namespace Nrtk;

internal sealed class TerraIntelTools : ITerraToolModule
{
    private const string ReadSchema = """
        {"type":"object","properties":{"after":{"type":"integer","minimum":0},"limit":{"type":"integer","minimum":1,"maximum":512},"through":{"type":"integer","minimum":0},"kind":{"type":"string"},"source":{"type":"string"},"atUs":{"type":"integer","minimum":0},"view":{"type":"string","enum":["summary","transitions"]}},"additionalProperties":false}
        """;

    public IReadOnlyList<TerraTool> Tools { get; } = [
        new("situation", "Краткая сводка личных знаний до 8 КиБ: время измерения, доставки, возраст и свежесть. Ответ фиксирует atUs/through. Полные данные доступны по details: повторите обе границы и offset=0, затем nextOffset. unreadDetails различает сводку и ещё не прочитанные сведения. Запрос не меняет курсор changes и не раскрывает текущий скрытый мир.",
            TerraToolJson.Schema("""{"type":"object","properties":{"atUs":{"type":"integer","minimum":0},"through":{"type":"integer","minimum":0},"offset":{"type":"integer","minimum":0},"limit":{"type":"integer","minimum":1,"maximum":4096}},"additionalProperties":false}"""), Research: true),
        new("changes", "Необязательная история для уточнения решения; ждать полного чтения не требуется. view=transitions показывает все формальные переходы отдельно, повторные таймеры свёрнуты с количеством и первой/последней позицией и временем; этот режим не подтверждает строки истории. view=summary выдаёт целые сводки по порядку и подтверждает только выданный нефильтрованный префикс. through/next фиксируют границу/продолжение. Ответ до 8 КиБ; unreadDetails/details ведут к точному event. Непрочитанное сохраняется.", TerraToolJson.Schema(ReadSchema)),
        new("events", "Личная история в кратких сводках до 8 КиБ. next продолжает выборку, through фиксирует границу, atUs ограничивает время получения. unreadDetails/details ведут к точной исходной записи через event.", TerraToolJson.Schema(ReadSchema), Research: true),
        new("reports", "Краткие сводки полученных донесений: источник, исходное время, последовательность и доставка. Ответ до 8 КиБ с next/through; большие поля явно помечены и доступны полностью через event. Старый замер остаётся в истории.", TerraToolJson.Schema(ReadSchema), Research: true),
        new("event", "Точная запись личной истории по position. part: record, payload, detail, input или decision. Возвращает текст либо JSON частями до 8 КиБ; продолжайте с nextOffset, единица offset — символ UTF-16, используйте только выданное продолжение. complete означает конец этой части. Чтение не сдвигает курсор changes и доступно без бюджета подготовки.",
            TerraToolJson.Schema("""{"type":"object","properties":{"position":{"type":"integer","minimum":1},"part":{"type":"string","enum":["record","payload","detail","input","decision"]},"offset":{"type":"integer","minimum":0},"limit":{"type":"integer","minimum":1,"maximum":4096}},"required":["position"],"additionalProperties":false}""")),
        new("request_report", "Запросить последние локально полученные сведения у подчинённого в своей цепочке командования. Запрос и каждая часть ответа занимают канал связи. Время замеров сохраняется. Отправка не раскрывает данные мгновенно и не создаёт нового измерения. Проверяйте report-response в changes/events: часть и общее число показывают полноту доставки.",
            TerraToolJson.Schema("""{"type":"object","properties":{"recipient":{"type":"string"},"id":{"type":"string"}},"required":["recipient","id"],"additionalProperties":false}"""), Mutates: true),
        new("subscriptions", "Поводы вызова включают observation, region, freshness, periodic-data, function, energy, charges, overflow, expired, interrupted, точный вид события или *. Без подписки потеря свежести телеметрии машины и её восстановление вызывают решение, старение наблюдений попадает в сводку. Если mode пропущен, действует Immediate: каждый подходящий новый срез может начать отдельное размышление без повторного вызова этого инструмента. observation или * с Immediate могут вызывать очень часто даже при стоящих машинах. Summary копит сведения к очередному решению, само его не запускает; Journal оставляет только историю. По умолчанию шумные наблюдения, свежесть и ход приказов накапливаются к обзору; срочные отказы и обязательные вводные вызывают отдельно. Выбирайте более частые вызовы под конкретную задачу; квоты нет. source ограничивает источник, minimum/maximum область; freshnessUs и periodUs в микросекундах (1000000 = 1 секунда), threshold задаёт порог. Указания и задачи старшего остаются обязательными.",
            TerraToolJson.Schema("""{"type":"object","properties":{"subscriptions":{"type":"array","items":{"type":"object","properties":{"id":{"type":"string"},"kind":{"type":"string"},"mode":{"type":"string","enum":["Immediate","Summary","Journal"]},"source":{"type":"string"},"minimum":{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}},"required":["x","y"]},"maximum":{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}},"required":["x","y"]},"freshnessUs":{"type":"integer","minimum":1},"periodUs":{"type":"integer","minimum":1},"threshold":{"type":"integer"}},"required":["id","kind"]}}},"required":["subscriptions"],"additionalProperties":false}"""), Mutates: true),
        new("set_interval", "Установить период обзора в модельных микросекундах: 1000000 = 1 секунда, 120000000 = 120 секунд. Исходные значения: штаб раз в120 секунд, лейтенант раз в30 секунд; менять эту настройку необязательно. Меньший период создаёт больше отдельных размышлений; выбирайте частоту под задачу, квоты и срока размышления нет. intervalUs=null отключает только таймер; обязательные вводные и подписки Immediate продолжают вызывать. Настройка применяется вместе с решением.",
            TerraToolJson.Schema("""{"type":"object","properties":{"intervalUs":{"type":["integer","null"],"minimum":1}},"required":["intervalUs"],"additionalProperties":false}"""), Mutates: true)
    ];

    private sealed record ReadArgs(int After = 0, int Limit = 128, int? Through = null,
        string? Kind = null, string? Source = null, long? AtUs = null, string View = "summary");
    private sealed record SituationArgs(long? AtUs = null, int? Through = null, int? Offset = null, int Limit = 2048);
    private sealed record SubscriptionArgs(CommandSubscription[] Subscriptions);
    private sealed record IntervalArgs(long? IntervalUs);
    private sealed record EventArgs(int Position, string Part = "record", int Offset = 0, int Limit = 2048);

    public object Invoke(TerraToolContext context, string name, JsonElement args)
    {
        try
        {
            if (name == "situation")
            {
                var query = TerraToolJson.Get<SituationArgs>(args);
                if (query.Offset != null && (query.AtUs == null || query.Through == null))
                    throw new ArgumentException("Для деталей повторите atUs и through из сводки.");
                var snapshot = context.Episode.CommandSituationOf(context.Actor, query.AtUs ?? context.Episode.NowUs,
                    query.Through ?? context.Episode.EventsFor(context.Actor).Count);
                return TerraToolJson.Success(TerraIntelOutput.Situation(snapshot, query.Offset, query.Limit));
            }
            if (name is "changes" or "events" or "reports")
            {
                var query = TerraToolJson.Get<ReadArgs>(args);
                if (query.View is not ("summary" or "transitions") || query.Limit is < 1 or > 512 ||
                    name == "reports" && query.View == "transitions")
                    throw new ArgumentException("Выберите summary или transitions для changes/events, limit от 1 до 512; reports использует summary.");
                if (name == "changes" && context.DecisionWindow is { } window)
                {
                    if (query.Through != null || query.AtUs != null)
                        throw new ArgumentException("У changes фиксированная граница решения; для другого времени используйте events.");
                    int? after = args.TryGetProperty("after", out _) ? query.After : null;
                    if (query.View == "transitions")
                    {
                        var first = context.Episode.ReadCommandChanges(context.Actor, window.Attempt, after, 512, acknowledge: false);
                        return TerraToolJson.Success(TerraIntelOutput.Transitions(first,
                            position => context.Episode.ReadCommandChanges(context.Actor, window.Attempt, position, 512, acknowledge: false),
                            query.Limit, query.Kind, query.Source));
                    }
                    var raw = context.Episode.ReadCommandChanges(context.Actor, window.Attempt,
                        after, query.Limit, query.Kind, query.Source, acknowledge: false);
                    var page = TerraIntelOutput.Page(raw, out int exposedThrough);
                    if (query.Kind == null && query.Source == null)
                        context.Episode.MarkCommandChangesRead(context.Actor, window.Attempt, raw.After, exposedThrough);
                    return TerraToolJson.Success(page);
                }
                if (query.View == "transitions")
                {
                    var first = context.Episode.CommandHistory(context.Actor, query.After, 512, query.Through, atUs: query.AtUs);
                    return TerraToolJson.Success(TerraIntelOutput.Transitions(first,
                        position => context.Episode.CommandHistory(context.Actor, position, 512, first.Through, atUs: query.AtUs),
                        query.Limit, query.Kind, query.Source));
                }
                var history = context.Episode.CommandHistory(context.Actor, query.After, query.Limit,
                    query.Through, name == "reports" ? "command-report" : query.Kind, query.Source, query.AtUs);
                return TerraToolJson.Success(TerraIntelOutput.Page(history, out _));
            }
            if (name == "event")
            {
                var query = TerraToolJson.Get<EventArgs>(args);
                if (query.Position < 1) throw new ArgumentException("Укажите положительную локальную position.");
                var entry = context.Episode.CommandHistory(context.Actor, query.Position - 1, 1, query.Position).Items.Single();
                return TerraToolJson.Success(TerraIntelOutput.Event(entry, query.Part, query.Offset, query.Limit));
            }
            if (name == "subscriptions")
            {
                var change = TerraToolJson.Get<SubscriptionArgs>(args);
                // The model validates the staged request atomically at apply.
                if (Episode.CommandSubscriptionsProblem(change.Subscriptions) is { } problem) throw new ArgumentException(problem);
                context.Stage(new() { CommandNotifications = new([.. change.Subscriptions]) });
                return TerraToolJson.Success(new { staged = true });
            }
            if (name == "request_report")
            {
                var request = TerraToolJson.Get<CommandReportRequest>(args);
                if (string.IsNullOrWhiteSpace(request.Id) || request.Recipient == context.Actor ||
                    !context.View.Addresses.Any(a => a.Address == request.Recipient && a.CanSend && !a.Group) ||
                    !context.Episode.CommandAncestors(request.Recipient).Contains(context.Actor))
                    throw new ArgumentException("Задайте номер и доступного подчинённого в своей цепочке командования.");
                context.Stage(new() { CommandReportRequest = request });
                return TerraToolJson.Success(new { staged = true, request.Id, request.Recipient });
            }
            if (name == "set_interval")
            {
                var change = TerraToolJson.Get<IntervalArgs>(args);
                if (!args.TryGetProperty("intervalUs", out _) || change.IntervalUs is <= 0 ||
                    change.IntervalUs > long.MaxValue - context.Episode.NowUs)
                    throw new ArgumentException("Задайте intervalUs > 0 либо null для отключения.");
                context.Stage(new() { CommandNotifications = new(IntervalUs: change.IntervalUs, SetInterval: true) });
                return TerraToolJson.Success(new { staged = true });
            }
            return TerraToolJson.Error("unknown_tool", "name", "Неизвестный инструмент сведений.", "Откройте help.", "help");
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidOperationException)
        {
            return TerraToolJson.Error("invalid_query", "parameters", ex.Message,
                "Проверьте локальную позицию, границу, размер страницы и типы параметров.", "help(" + name + ")");
        }
    }
}
