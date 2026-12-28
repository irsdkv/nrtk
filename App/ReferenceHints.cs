using Godot;

namespace Nrtk;

internal static class ReferenceHints
{
    internal static string Summary(IReadOnlyList<(string Phrase, ReferenceSyntax Syntax)> phrases)
    {
        if (phrases.Count == 0) return "В тексте нет команд.";
        int recognized = 0, freeText = 0, invalid = 0;
        for (int i = 0; i < phrases.Count; i++)
        {
            if (phrases[i].Syntax == ReferenceSyntax.Command) recognized++;
            else if (phrases[i].Syntax == ReferenceSyntax.Invalid && invalid == 0) invalid = i + 1;
            else if (phrases[i].Syntax == ReferenceSyntax.Text && freeText == 0) freeText = i + 1;
        }
        string count = $"Распознано фраз · {recognized} из {phrases.Count}.";
        if (invalid > 0) return $"{count} №{invalid} — ошибка формата.\nТакая фраза включает ожидание.";
        if (freeText > 0) return $"{count} №{freeText} — текст без команды.\nПример отдельной строки — «Без воздействия».";
        return $"{count} Выполнение зависит от условий и прав.";
    }

    internal static void Bind(TextEdit editor, Label hint)
    {
        string empty = hint.Text;
        hint.MouseFilter = Control.MouseFilterEnum.Pass;
        editor.TextChanged += Update;
        editor.TextSet += Update;
        Update();

        void Update()
        {
            var phrases = ReferenceProgram.Preview(editor.Text);
            hint.Text = phrases.Count == 0 ? empty : Summary(phrases);
            hint.TooltipText = string.Join("\n", phrases.Select(p => p.Syntax switch
            {
                ReferenceSyntax.Command => $"Распознано · {p.Phrase}",
                ReferenceSyntax.Invalid => $"Ошибка формата, ожидание · {p.Phrase}",
                _ => $"Свободный текст без команды · {p.Phrase}"
            }));
        }
    }
}
