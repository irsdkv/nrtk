using System.Globalization;

namespace Nrtk;

// Suggestions are opt-in for numeric and reference-command fields. Unknown speech stays intact.
internal static class RussianVoice
{
    internal static string? SuggestSeconds(string text)
    {
        if (!Seconds(text, out decimal seconds, out _)) return null;
        string value = seconds.ToString("0.############################", CultureInfo.InvariantCulture);
        return value != text.Trim() ? value : null;
    }

    internal static string? SuggestClock(string text)
    {
        if (!Seconds(text, out decimal seconds, out bool hasUnits) || !hasUnits ||
            seconds < 0 || seconds >= 86_400 || seconds != decimal.Truncate(seconds)) return null;
        string clock = TimeSpan.FromSeconds((double)seconds).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
        return clock != text.Trim() ? clock : null;
    }

    private static bool Seconds(string text, out decimal seconds, out bool hasUnits)
    {
        seconds = 0;
        hasUnits = false;
        if (TryNumber(text, out string scalar)) return decimal.TryParse(scalar, CultureInfo.InvariantCulture, out seconds);
        var words = text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int from = 0, previousUnit = int.MaxValue;
        try
        {
            for (int i = 0; i < words.Length; i++)
            {
                int unit = words[i] switch
                {
                    "час" or "часа" or "часов" => 3_600,
                    "минута" or "минуты" or "минут" => 60,
                    "секунда" or "секунды" or "секунд" => 1,
                    _ => 0
                };
                if (unit == 0) continue;
                if (unit >= previousUnit || !TryNumber(string.Join(' ', words[from..i]), out string value) ||
                    !decimal.TryParse(value, CultureInfo.InvariantCulture, out decimal number) || number < 0) return false;
                seconds += checked(number * unit);
                previousUnit = unit;
                from = i + 1;
                hasUnits = true;
            }
        }
        catch (OverflowException) { return false; }
        return hasUnits && from == words.Length;
    }

    private static readonly string[] FixedCommands =
    [
        "Жди", "Действуй", "Жди задачи", "Без воздействия", "Воздействуй", "Оспаривай позицию",
        "Разведывай позицию", "Поддерживай позицию", "Повторяй маршрут", "К отметке", "Остановись",
        "Выключи привод", "Отмени поручение"
    ];

    private static readonly Dictionary<string, int> Numbers = new(StringComparer.Ordinal)
    {
        ["ноль"] = 0, ["нуль"] = 0, ["один"] = 1, ["одна"] = 1, ["два"] = 2, ["две"] = 2,
        ["три"] = 3, ["четыре"] = 4, ["пять"] = 5, ["шесть"] = 6, ["семь"] = 7, ["восемь"] = 8,
        ["девять"] = 9, ["десять"] = 10, ["одиннадцать"] = 11, ["двенадцать"] = 12,
        ["тринадцать"] = 13, ["четырнадцать"] = 14, ["пятнадцать"] = 15, ["шестнадцать"] = 16,
        ["семнадцать"] = 17, ["восемнадцать"] = 18, ["девятнадцать"] = 19, ["двадцать"] = 20,
        ["тридцать"] = 30, ["сорок"] = 40, ["пятьдесят"] = 50, ["шестьдесят"] = 60,
        ["семьдесят"] = 70, ["восемьдесят"] = 80, ["девяносто"] = 90, ["сто"] = 100,
        ["двести"] = 200, ["триста"] = 300, ["четыреста"] = 400, ["пятьсот"] = 500,
        ["шестьсот"] = 600, ["семьсот"] = 700, ["восемьсот"] = 800, ["девятьсот"] = 900
    };

    internal static string? SuggestNumber(string text) => TryNumber(text, out string number) && number != text.Trim()
        ? number : null;

    internal static bool TryNumber(string text, out string number)
    {
        number = "";
        string value = text.Trim().TrimEnd('.', '!', '?').TrimEnd();
        if (Literal(value, out number)) return true;
        string[] words = value.ToLowerInvariant().Replace('ё', 'е')
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return false;
        bool negative = words[0] == "минус";
        if (negative || words[0] == "плюс") words = words[1..];
        int marker = Array.FindIndex(words, w => w is "запятая" or "точка");
        var whole = marker < 0 ? words : words[..marker];
        if (!Integer(whole, out int integer)) return false;
        string fraction = "";
        if (marker >= 0)
        {
            var tail = words[(marker + 1)..];
            if (tail.Length == 0) return false;
            if (tail.All(w => Numbers.TryGetValue(w, out int digit) && digit < 10))
                fraction = string.Concat(tail.Select(w => Numbers[w].ToString(CultureInfo.InvariantCulture)));
            else if (Integer(tail, out int digits) && digits is > 0 and < 1_000)
                fraction = digits.ToString(CultureInfo.InvariantCulture);
            else return false;
        }
        return Literal((negative ? "-" : "") + integer.ToString(CultureInfo.InvariantCulture) +
            (marker < 0 ? "" : "." + fraction), out number);
    }

    private static bool Literal(string text, out string number)
    {
        number = "";
        if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal value)) return false;
        number = value.ToString("0.############################", CultureInfo.InvariantCulture);
        return true;
    }

    private static bool Integer(string[] words, out int value)
    {
        value = 0;
        if (words.Length == 0) return false;
        int group = 0, rank = 4, previousScale = int.MaxValue;
        foreach (string word in words)
        {
            int scale = word switch
            {
                "тысяча" or "тысячи" or "тысяч" => 1_000,
                "миллион" or "миллиона" or "миллионов" => 1_000_000,
                _ => 0
            };
            if (scale > 0)
            {
                if (scale >= previousScale) return false;
                value += (group == 0 ? 1 : group) * scale;
                group = 0;
                rank = 4;
                previousScale = scale;
                continue;
            }
            if (!Numbers.TryGetValue(word, out int part)) return false;
            if (part == 0) return words.Length == 1;
            int nextRank = part >= 100 ? 3 : part >= 20 ? 2 : 1;
            if (nextRank >= rank || part is >= 10 and < 20 && rank <= 2) return false;
            group += part;
            rank = nextRank;
        }
        value += group;
        return true;
    }

    internal static string? SuggestCommand(string text)
    {
        var phrases = text.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (phrases.Length == 0) return null;
        List<string> result = [];
        bool changed = false;
        foreach (string phrase in phrases)
        {
            string? normalized = null;
            foreach (string prefix in new[] { "К точке ", "Задним ходом к точке ", "Через точку ", "Обратно через точку " })
            {
                if (!phrase.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!TryPoint(phrase[prefix.Length..], out string point)) return null;
                normalized = prefix + point;
                break;
            }
            normalized ??= FixedCommands.FirstOrDefault(command =>
                command.Equals(phrase.TrimEnd('.', '!', '?'), StringComparison.OrdinalIgnoreCase));
            if (normalized == null)
            {
                // Parameter names remain byte-for-byte intact. Addressed actor prefixes are not removed.
                if (ReferenceProgram.Preview(phrase) is not [{ Syntax: ReferenceSyntax.Command }]) return null;
                normalized = phrase;
            }
            changed |= normalized != phrase;
            result.Add(normalized);
        }
        return changed ? string.Join('\n', result) : null;
    }

    internal static bool TryPoint(string text, out string point)
    {
        point = "";
        string value = text.Trim().TrimEnd('.', '!', '?').TrimEnd();
        string[] coordinates;
        if (value.StartsWith("икс ", StringComparison.OrdinalIgnoreCase))
        {
            int y = value.IndexOf(" игрек ", StringComparison.OrdinalIgnoreCase);
            if (y < 0) return false;
            coordinates = [value[4..y], value[(y + 7)..]];
        }
        else
        {
            coordinates = value.Split(',', StringSplitOptions.TrimEntries);
            if (coordinates.Length == 2 && Literal(coordinates[0], out _) && Literal(coordinates[1], out _))
            {
                int comma = value.IndexOf(',');
                // «45,82» is one decimal number; it cannot silently become the point (45, 82).
                if (comma > 0 && comma + 1 < value.Length &&
                    !char.IsWhiteSpace(value[comma - 1]) && !char.IsWhiteSpace(value[comma + 1])) return false;
            }
            if (coordinates.Length != 2)
            {
                coordinates = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                // Without a spoken separator, only an existing pair of digit literals is unambiguous.
                if (coordinates.Length != 2 || !Literal(coordinates[0], out _) || !Literal(coordinates[1], out _)) return false;
            }
        }
        if (coordinates.Length != 2 || !TryNumber(coordinates[0], out string x) || !TryNumber(coordinates[1], out string yValue)) return false;
        point = x + " " + yValue;
        return true;
    }
}
