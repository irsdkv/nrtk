using Godot;

namespace Nrtk;

internal static class ReferenceHints
{
    internal static string? PayloadAdvice(ProgramSpec program, ActorRole role, bool controlsPayload) =>
        program != ProgramSpec.Reference ? null : role switch
        {
            ActorRole.Operator or ActorRole.Onboard when controlsPayload =>
                "По умолчанию на воздействие по свежим отметкам могут уйти все заряды. " +
                "Для запрета напишите отдельной строкой «Без воздействия». Задача и указание могут изменить правило устава.",
            ActorRole.Commander or ActorRole.Leader =>
                "В поручении командир передаёт только точку. Оператор со встроенной программой может потратить все заряды по свежим отметкам. " +
                "Чтобы сберечь их, дайте указание «Без воздействия» самому оператору.",
            _ => null
        };

    internal static string? WaitLabel(ReferenceWait wait) => wait switch
    {
        ReferenceWait.Always => "Ожидание.",
        ReferenceWait.WithoutTask => "Без задачи — ожидание.",
        _ => null
    };

    internal static string Summary(KnownTask task, Terrain terrain)
    {
        var phrases = ReferenceProgram.Preview(task.Text, terrain, out var wait);
        string text = Summary(phrases, terrain, wait);
        if (task.Destination is not { } point) return text;
        string target = terrain.Contains(point) ? "Точка задачи задана отдельно." :
            $"Точка задачи вне карты. X 0…{terrain.Width}, Y 0…{terrain.Height} м.";
        return $"{target} {text}";
    }

    private static string Summary(IReadOnlyList<(string Phrase, ReferenceSyntax Syntax)> phrases,
        Terrain terrain, ReferenceWait wait)
    {
        if (phrases.Count == 0) return "В тексте нет команд.";
        int recognized = 0, freeText = 0, invalid = 0, outside = 0;
        for (int i = 0; i < phrases.Count; i++)
        {
            if (phrases[i].Syntax is ReferenceSyntax.Command or ReferenceSyntax.OutsideMap) recognized++;
            if (phrases[i].Syntax == ReferenceSyntax.OutsideMap && outside == 0) outside = i + 1;
            else if (phrases[i].Syntax == ReferenceSyntax.Invalid && invalid == 0) invalid = i + 1;
            else if (phrases[i].Syntax == ReferenceSyntax.Text && freeText == 0) freeText = i + 1;
        }
        string count = $"Распознано фраз · {recognized} из {phrases.Count}.";
        string suffix = WaitLabel(wait) is { } label ? $" {label}" : "";
        if (outside > 0)
        {
            string detail = invalid > 0 ? $"№{invalid} — ошибка формата." :
                freeText > 0 ? $"№{freeText} — текст без команды." : count;
            return $"№{outside} — точка вне карты. X 0…{terrain.Width}, Y 0…{terrain.Height} м.\n{detail}{suffix}";
        }
        if (invalid > 0) return $"{count} №{invalid} — ошибка формата.{suffix}";
        if (recognized == 0) return "Свободный текст без команд.";
        if (freeText > 0) return $"{count} №{freeText} — текст без команды.{suffix}";
        return $"{count} Выполнение зависит от условий и прав.";
    }

    internal const string VehicleNameWarning = "Имя машины не подходит для команд.";

    internal static bool CanName(string name) =>
        name.Trim() == name && name.IndexOfAny([';', '\n', '\r']) < 0;

    // «Передай» splits on the first slash. The candidate may contain another one.
    internal static bool CanNameTransferVehicle(string name) => CanName(name) && !name.Contains('/');

    // Name the machine even with a single feed. The charter or a later task can select a different one.
    internal static string? Example(string text, string phrase, string vehicle, bool barePrimary)
    {
        string scope = $"Машина {vehicle}";
        bool named = false, bare = false;
        foreach (var (command, syntax) in ReferenceProgram.Preview(text))
        {
            if (syntax == ReferenceSyntax.Text) continue;
            if (syntax != ReferenceSyntax.Command) return null;
            if (command == scope && !bare) { named = true; continue; }
            string lower = command.ToLowerInvariant();
            if (lower == "действуй") continue;
            if (!named && !barePrimary) return null;
            if (!named) bare = true;
            bool compatible = phrase == "Остановись" ? lower == "без воздействия" :
                lower is "остановись" or "выключи привод" or "к отметке" ||
                lower.StartsWith("к точке ") || lower.StartsWith("задним ходом к точке ");
            if (!compatible) return null;
        }
        // Selecting a machine after a bare route could erase the route. Qualify both together.
        string draft = text.Length == 0 ? "" : text + "\n";
        if (named) return draft + phrase;
        return bare ? $"{scope}; {draft}{phrase}" : $"{draft}{scope}; {phrase}";
    }

    internal static void Bind(TextEdit editor, Label hint, Terrain terrain, bool live = false,
        ActorRole? directiveRole = null)
    {
        string empty = hint.Text;
        var normal = hint.GetThemeColor("font_color");
        hint.MouseFilter = Control.MouseFilterEnum.Pass;
        editor.TextChanged += Update;
        editor.TextSet += Update;
        Update();

        void Update()
        {
            var phrases = ReferenceProgram.Preview(editor.Text, terrain, out var wait);
            hint.Text = phrases.Count == 0 ? empty : Summary(phrases, terrain, wait);
            if (live)
            {
                bool warning = phrases.Any(p => p.Syntax != ReferenceSyntax.Command);
                if (warning && phrases.All(p => p.Syntax == ReferenceSyntax.Text))
                    hint.Text = "Команд не распознано. Встроенная программа продолжит действовать по своим правилам.";
                if (!warning && wait != ReferenceWait.None && directiveRole is ActorRole.Operator or ActorRole.Onboard)
                {
                    warning = true;
                    hint.Text = wait == ReferenceWait.Always
                        ? "«Жди» блокирует новые команды машине. Маршрут сохраняется. Для выхода добавьте «Действуй»."
                        : "Без действующей задачи программа будет ждать. Принятый маршрут остаётся в силе.";
                }
                hint.AddThemeColorOverride("font_color", warning ? AtlasUi.Rust : normal);
                hint.AddThemeFontOverride("font", warning ? AtlasUi.Bold : AtlasUi.Body);
            }
            hint.TooltipText = string.Join("\n", phrases.Select(p => p.Syntax switch
            {
                ReferenceSyntax.OutsideMap => $"Распознано, точка вне карты · {p.Phrase}",
                ReferenceSyntax.Command => $"Распознано · {p.Phrase}",
                ReferenceSyntax.Invalid => $"Ошибка формата · {p.Phrase}",
                _ => $"Свободный текст без команды · {p.Phrase}"
            }));
        }
    }
}
