namespace Nrtk;

internal enum VoiceControlKind { Cancel, Actor, Vehicle, Battery, Map, Messages, Mail, Directive, Overview }

internal sealed record VoiceControlContext(string[] Actors, string[] Eligible, string[] Vehicles,
    string[] Addresses, (string Name, string[] Actors)[] Groups, string? Actor);

internal sealed record VoiceControlRequest(VoiceControlKind Kind, string? Name = null,
    string[]? Actors = null, string? Draft = null);

// This finite UI vocabulary only prepares navigation or a normal composer. It cannot submit game effects.
internal static class VoiceControl
{
    internal static bool Resolve(string text, VoiceControlContext context,
        out VoiceControlRequest request, out string message)
    {
        request = new(VoiceControlKind.Cancel);
        message = "Команда не распознана. Используйте пример или обычные элементы интерфейса.";
        string value = text.Trim();
        VoiceControlKind? simple = value.TrimEnd('.', '!', '?').ToLowerInvariant() switch
        {
            "отменить ввод" => VoiceControlKind.Cancel,
            "покажи заряд" or "покажи состояние" => VoiceControlKind.Battery,
            "открой карту" => VoiceControlKind.Map,
            "открой сообщения" => VoiceControlKind.Messages,
            "открой почту" => VoiceControlKind.Mail,
            "открой указания" => VoiceControlKind.Directive,
            "обзор стороны" => VoiceControlKind.Overview,
            _ => null
        };
        if (simple is { } kind) return Accepted(new(kind), out request, out message);

        string? After(string prefix) => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? value[prefix.Length..].Trim() : null;
        if (After("выбери машину ") is { } vehicle)
        {
            string? exact = Exact(vehicle, context.Vehicles);
            if (exact == null) { message = "Машина не найдена однозначно среди доступных для просмотра. Проверьте точное имя."; return false; }
            return Accepted(new(VoiceControlKind.Vehicle, exact), out request, out message);
        }
        if ((After("открой чат ") ?? After("почта ")) is { } address)
        {
            string? exact = Exact(address, context.Addresses);
            if (exact == null) { message = "Адрес не найден однозначно среди разрешённых адресов выбранного участника. Выберите участника и проверьте адрес."; return false; }
            return Accepted(new(VoiceControlKind.Mail, exact), out request, out message);
        }
        if ((After("выбери участника ") ?? After("выбери ")) is { } actors)
        {
            if (!Audience(actors, context.Actors, context.Groups, out var names))
            { message = "Участники не найдены однозначно. Используйте точные имена через «и» или имя группы «все …»."; return false; }
            if (names.Length == 1) return Accepted(new(VoiceControlKind.Actor, names[0]), out request, out message);
            if (names.Any(name => !context.Eligible.Contains(name)))
            { message = "Не все выбранные участники принимают указания игрока. Выбор не изменён."; return false; }
            return Accepted(new(VoiceControlKind.Directive, Actors: names), out request, out message);
        }
        if (After("указание ") is { } audience && Audience(audience, context.Eligible, context.Groups, out var selected))
            return Accepted(new(VoiceControlKind.Directive, Actors: selected), out request, out message);

        var addressed = new List<VoiceControlRequest>();
        for (int comma = value.IndexOf(','); comma >= 0; comma = value.IndexOf(',', comma + 1))
        {
            string prefix = value[..comma].Trim();
            if (prefix.StartsWith("указание ", StringComparison.OrdinalIgnoreCase)) prefix = prefix[9..].Trim();
            if (!Audience(prefix, context.Eligible, context.Groups, out var names)) continue;
            if (Command(value[(comma + 1)..].Trim()) is { } draft)
                addressed.Add(new(VoiceControlKind.Directive, Actors: names, Draft: draft));
        }
        if (addressed.Count == 1) return Accepted(addressed[0], out request, out message);
        if (addressed.Count > 1) { message = "Адресаты и команда неоднозначны. Разделите выбор участников и указание."; return false; }
        if (Command(value) is { } plain)
        {
            if (context.Actor == null || !context.Eligible.Contains(context.Actor))
            { message = "Выберите участника, принимающего указания, или назовите его перед командой."; return false; }
            return Accepted(new(VoiceControlKind.Directive, Actors: [context.Actor], Draft: plain), out request, out message);
        }
        if (value.Contains(',')) message = "Не удалось однозначно определить адресатов и команду. Имена не отброшены; ничего не передано.";
        return false;

    }

    private static bool Accepted(VoiceControlRequest result, out VoiceControlRequest request, out string message)
    {
        request = result;
        message = Describe(result);
        return true;
    }

    private static string? Exact(string value, IEnumerable<string> choices)
    {
        var matches = choices.Where(name => name.Equals(value, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool Audience(string text, string[] available, (string Name, string[] Actors)[] groups,
        out string[] names)
    {
        names = [];
        List<string[]> matches = [];
        foreach (var group in groups.Where(group => group.Name.Equals(text, StringComparison.OrdinalIgnoreCase)))
            if (group.Actors.Length > 0 && group.Actors.All(available.Contains)) matches.Add(group.Actors);
        Read(text.Trim(), []);
        if (matches.Count != 1 || matches[0].Distinct(StringComparer.Ordinal).Count() != matches[0].Length) return false;
        names = matches[0];
        return true;

        void Read(string remaining, string[] chosen)
        {
            if (matches.Count > 1 || chosen.Length >= available.Length) return;
            foreach (string name in available)
            {
                if (!remaining.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                string suffix = remaining[name.Length..];
                if (suffix.Length == 0) matches.Add([.. chosen, name]);
                else if (suffix.StartsWith(" и ", StringComparison.OrdinalIgnoreCase)) Read(suffix[3..].Trim(), [.. chosen, name]);
                else if (suffix.StartsWith(',')) Read(suffix[1..].Trim(), [.. chosen, name]);
            }
        }
    }

    private static string? Command(string text)
    {
        string draft = RussianVoice.SuggestCommand(text) ?? text;
        var phrases = ReferenceProgram.Preview(draft);
        return phrases.Count > 0 && phrases.All(phrase => phrase.Syntax == ReferenceSyntax.Command) ? draft : null;
    }

    internal static string Describe(VoiceControlRequest request) => request.Kind switch
    {
        VoiceControlKind.Cancel => "Закроем ввод. Принятые указания и маршруты сохранятся.",
        VoiceControlKind.Actor => $"Выберем сведения участника «{request.Name}». Полномочия не меняются.",
        VoiceControlKind.Vehicle => $"Откроем машину «{request.Name}» в текущем представлении.",
        VoiceControlKind.Battery => "Откроем состояние выбранной машины: заряд, время замера и доступность сведений.",
        VoiceControlKind.Map => "Вернёмся к карте и краткой сводке.",
        VoiceControlKind.Messages => "Откроем полученные сообщения выбранного участника.",
        VoiceControlKind.Mail => request.Name == null ? "Откроем почту. Адрес и отправка подтверждаются отдельно."
            : $"Откроем почту по адресу «{request.Name}». Письмо не отправляется.",
        VoiceControlKind.Overview => "Откроем исследовательский обзор стороны, если он доступен.",
        VoiceControlKind.Directive => "Откроем указание" + (request.Actors == null ? " выбранным участникам" :
            " для " + string.Join(", ", request.Actors.Select(name => $"«{name}»"))) + ". Ничего не применено." +
            (request.Draft == null ? "" : "\nЧерновик:\n" + request.Draft),
        _ => ""
    };
}
