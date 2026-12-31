using System.Text.Json;

namespace Nrtk;

internal sealed class TerraToolCatalog
{
    const string Empty = """{"type":"object","properties":{},"additionalProperties":false}""";
    readonly ITerraToolModule[] modules = [new TerraMapTools(), new TerraIntelTools(), new TerraOrganizationTools(), new TerraProgramTools()];
    readonly Dictionary<string, ITerraToolModule> owners;
    public IReadOnlyList<TerraTool> Tools { get; }

    public TerraToolCatalog()
    {
        TerraTool[] core = [
            new("briefing", "Личные вводные, правила цели, сведения штаба, сообщения игрока, действующие ограничения и состояние подготовки. Бесплатно; не заменяет чтение полного changes.", TerraToolJson.Schema(Empty)),
            new("help", "Каталог инструментов или полная справка по name: поля, единицы, значения, примеры, предусловия, последствия и ошибки. Доступна всегда, не расходует подготовку.", TerraToolJson.Schema("""{"type":"object","properties":{"name":{"type":"string"}},"additionalProperties":false}""")),
            new("prepared_requests", "Полные первоначальные запросы и намерения текущего решения. Список: after/limit и явный next; большой запрос: index/offset и nextOffset в символах JSON-текста. Выдача до8КиБ, без ограничения общего объёма. Не означает отправку или исполнение; проверяйте orders/changes.",
                TerraToolJson.Schema("""{"type":"object","properties":{"after":{"type":"integer","minimum":0},"limit":{"type":"integer","minimum":1,"maximum":128},"index":{"type":"integer","minimum":0},"offset":{"type":"integer","minimum":0}},"additionalProperties":false}""")),
            new("ready", "Подтвердить актуальные вводные до старта. Изменение затронутого состава/задачи/ресурса снимает готовность. Для старта нужны оба штаба и все созданные лейтенанты.", TerraToolJson.Schema(Empty))
        ];
        owners = modules.SelectMany(m => m.Tools.Select(t => (t.Name, Module: m))).ToDictionary(t => t.Name, t => t.Module);
        Tools = [.. core, .. modules.SelectMany(m => m.Tools)];
        if (Tools.DistinctBy(t => t.Name).Count() != Tools.Count) throw new InvalidOperationException("Инструменты игры повторяют имена.");
    }

    public object Invoke(TerraToolContext context, string name, JsonElement args)
    {
        var tool = Tools.FirstOrDefault(t => t.Name == name);
        if (tool == null) return TerraToolJson.Error("unknown_tool", "name", "Неизвестный инструмент.", "Откройте каталог help.", "help");
        if (args.ValueKind != JsonValueKind.Object)
            return TerraToolJson.Error("invalid_arguments", "arguments", "Ожидается объект параметров.", "Откройте справку инструмента.", name);
        bool pinnedSituationDetail = name == "situation" && args.TryGetProperty("offset", out _) &&
            args.TryGetProperty("atUs", out _) && args.TryGetProperty("through", out _);
        if (tool.Research && !pinnedSituationDetail && context.Preparation is { } preparation && !preparation.Research(context.Actor))
            return TerraToolJson.Error("research_exhausted", "research", "Бюджет исследования исчерпан.", "Справка, оформление решений и ready остаются доступны.", "help");
        try
        {
            if (name == "help")
            {
                if (!args.TryGetProperty("name", out var requested)) return TerraToolJson.Success(Tools);
                var found = Tools.FirstOrDefault(t => t.Name == requested.GetString());
                return found == null ? TerraToolJson.Error("unknown_tool", "name", "Нет такой справки.", "Запросите help без name.", "help") : TerraToolJson.Success(found);
            }
            if (name == "briefing") return Briefing(context);
            if (name == "prepared_requests") return TerraPreparedRequests.Read(context, args);
            if (name == "ready")
            {
                if (context.Preparation == null) return TerraToolJson.Error("already_started", "ready", "Подготовка завершена.", "Продолжайте бой через инструменты.", "briefing");
                context.Preparation.Ready(context.Actor);
                return TerraToolJson.Success(new { ready = true, revision = context.Preparation.Revision(context.Actor) });
            }
            return owners[name].Invoke(context, name, args);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            return TerraToolJson.Error("invalid_arguments", "arguments", error.Message, "Исправьте параметры по справке и повторите вызов.", name);
        }
    }

    public static object Briefing(TerraToolContext context) => TerraBriefing.Create(context);
}
