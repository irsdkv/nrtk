namespace Nrtk;

static class RussianVoiceChecks
{
    public static void Run()
    {
        foreach (var (speech, expected) in new[]
        {
            ("сорок пять", "45"), ("восемьдесят два", "82"), ("ноль", "0"), ("минус двести пять", "-205"),
            ("ноль запятая ноль пять", "0.05"), ("один точка двадцать пять", "1.25"),
            ("два миллиона триста тысяч сорок один", "2300041"), ("45,5", "45.5")
        })
            Check.That(RussianVoice.TryNumber(speech, out string number) && number == expected,
                $"Explicit spoken scalar retains its numeric value: {speech}");
        foreach (string speech in new[] { "", "минус", "один два", "двадцать десять", "ноль пять", "тридцать метров",
            "тысяча миллион", "ноль запятая", "ноль запятая миллион", "ноль запятая пять запятая два", "NaN", "Infinity" })
            Check.That(!RussianVoice.TryNumber(speech, out _), $"Unknown or ambiguous scalar is not guessed: {speech}");
        Check.That(RussianVoice.SuggestNumber("45") == null && RussianVoice.SuggestNumber("сорок пять") == "45",
            "A normalized scalar is a suggestion only when it differs from the reviewed text");

        foreach (var (speech, expected) in new[]
        {
            ("к точке сорок пять, восемьдесят два", "К точке 45 82"),
            ("Через точку икс сорок пять игрек минус восемьдесят два", "Через точку 45 -82"),
            ("Задним ходом к точке 45,5 82,2", "Задним ходом к точке 45.5 82.2"),
            ("Обратно через точку ноль, ноль.", "Обратно через точку 0 0"),
            ("жди задачи.", "Жди задачи"),
            ("Машина Атлас 2; к точке сорок пять, восемьдесят два", "Машина Атлас 2\nК точке 45 82")
        })
        {
            string? suggestion = RussianVoice.SuggestCommand(speech);
            Check.That(suggestion == expected && ReferenceProgram.Preview(suggestion).All(p => p.Syntax == ReferenceSyntax.Command),
                $"Suggested commands use the existing reference syntax: {speech}");
        }
        foreach (string speech in new[] { "Альфа, к точке сорок пять, восемьдесят два", "Бета, остановись",
            "К точке сорок пять восемьдесят два", "К точке сорок пять", "К точке 45 82; объясни почему",
            "К точке 45,82", "К точке 45 82", "Покажи заряд", "Отменить ввод", "Привет сорок пять" })
            Check.That(RussianVoice.SuggestCommand(speech) == null,
                $"No partial rewrite, hidden retargeting or invented command: {speech}");
        Check.That(RussianVoice.SuggestCommand("Машина Атлас.; к точке сорок пять, восемьдесят два") ==
            "Машина Атлас.\nК точке 45 82", "An explicit machine name is never silently corrected");
    }
}
