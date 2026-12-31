using Godot;

namespace Nrtk;

internal static class ReferenceHints
{
    internal static string? PayloadAdvice(ProgramSpec program, ActorRole role, bool controlsPayload,
        Telemetry? sample = null)
    {
        if (program != ProgramSpec.Reference) return null;
        if (role is ActorRole.Commander or ActorRole.Leader)
            return "В поручении командир передаёт только точку. По свежим отметкам встроенная программа оператора " +
                "может потратить все заряды обычной нагрузки. Чтобы сберечь их, дайте указание «Без воздействия» самому оператору.";
        if (role is not (ActorRole.Operator or ActorRole.Onboard) || !controlsPayload) return null;

        const string ordinaryWarning = "По умолчанию программа может израсходовать все заряды обычной нагрузки по свежим отметкам.";
        static bool Ordinary(DeviceStatus d) => d.Use == null && d.WorkReachM == 0;
        var loads = sample?.Devices.Where(d => d.Function == FunctionKind.Payload).ToArray();
        string use = loads switch
        {
            [{ Use.Mode: DeliveryMode.Drop }] => "По отметкам груз не сбрасывается. Без заданной точки нагрузки " +
                "каждый сброс требует нового указания. На основной машине с такой точкой сбросы могут повторяться.",
            { Length: > 0 } when loads.All(Ordinary) => ordinaryWarning,
            { Length: > 0 } when !loads.Any(Ordinary) =>
                "Для применения этой нагрузки одной свежей отметки недостаточно.",
            _ => ordinaryWarning + " Для сброса, одноразового носителя и инструмента одной отметки недостаточно."
        };
        return use + " Для запрета напишите отдельной строкой «Без воздействия». Задача и указание могут изменить правило устава.";
    }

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

    internal static bool CanName(string name) => ReferenceProgram.CanName(name);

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

    internal static (string Text, string Tooltip, bool Warning) Feedback(string text, Terrain terrain,
        bool live = false, ActorRole? directiveRole = null, string empty = "В тексте нет команд.")
    {
        var phrases = ReferenceProgram.Preview(text, terrain, out var wait);
        string message = phrases.Count == 0 ? empty : Summary(phrases, terrain, wait);
        bool warning = false;
        if (live)
        {
            warning = phrases.Any(p => p.Syntax != ReferenceSyntax.Command);
            if (warning && phrases.All(p => p.Syntax == ReferenceSyntax.Text))
                message = "Команд не распознано. Встроенная программа продолжит действовать по своим правилам.";
            if (!warning && wait != ReferenceWait.None && directiveRole is ActorRole.Operator or ActorRole.Onboard)
            {
                warning = true;
                message = wait == ReferenceWait.Always
                    ? "«Жди» блокирует новые команды машине. Маршрут сохраняется. Для выхода добавьте «Действуй»."
                    : "Без действующей задачи программа будет ждать. Принятый маршрут остаётся в силе.";
            }
        }
        string tooltip = string.Join("\n", phrases.Select(p => p.Syntax switch
        {
            ReferenceSyntax.OutsideMap => $"Распознано, точка вне карты · {p.Phrase}",
            ReferenceSyntax.Command => $"Распознано · {p.Phrase}",
            ReferenceSyntax.Invalid => $"Ошибка формата · {p.Phrase}",
            _ => $"Свободный текст без команды · {p.Phrase}"
        }));
        return (message, tooltip, warning);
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
            var feedback = Feedback(editor.Text, terrain, live, directiveRole, empty);
            hint.Text = feedback.Text;
            hint.TooltipText = feedback.Tooltip;
            if (!live) return;
            hint.AddThemeColorOverride("font_color", feedback.Warning ? AtlasUi.Rust : normal);
            hint.AddThemeFontOverride("font", feedback.Warning ? AtlasUi.Bold : AtlasUi.Body);
        }
    }
}
