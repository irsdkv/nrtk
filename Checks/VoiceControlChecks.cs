namespace Nrtk;

static class VoiceControlChecks
{
    public static void Run()
    {
        var context = new VoiceControlContext(["Альфа", "Бета", "Сервис"], ["Альфа", "Бета"],
            ["Атлас", "Атлас 2"], ["Бета", "Группа Север"], [("все Красные", ["Альфа", "Бета"])], "Альфа");
        Check.That(Parse("Альфа, к точке сорок пять, восемьдесят два").Draft == "К точке 45 82",
            "The canonical addressed Russian route becomes an ordinary draft");
        var multiple = Parse("Альфа и Бета, к точке сорок пять, восемьдесят два");
        Check.That(multiple.Actors!.SequenceEqual(["Альфа", "Бета"]) && multiple.Draft == "К точке 45 82",
            "Every explicitly named eligible recipient remains in the reviewed route");
        Check.That(Parse("выбери все Красные").Actors!.SequenceEqual(["Альфа", "Бета"]), "Side groups use the supplied eligible members");
        Check.That(Parse("выбери Альфа").Name == "Альфа" && Parse("выбери машину Атлас 2").Name == "Атлас 2",
            "UI selection keeps exact current identities");
        Check.That(Parse("открой чат Группа Север") is { Kind: VoiceControlKind.Mail, Name: "Группа Север", Draft: null },
            "A permitted group address opens mail without expanding its members or supplying message text");
        Check.That(Parse("покажи заряд").Kind == VoiceControlKind.Battery && Parse("отменить ввод").Kind == VoiceControlKind.Cancel,
            "Accessible status navigation and input cancellation have separate purposes");
        Check.That(Parse("К точке 45 82").Actors!.SequenceEqual(["Альфа"]), "Only an unaddressed command uses the selected eligible actor");
        foreach (string text in new[] { "Гамма, к точке сорок пять, восемьдесят два", "Сервис, остановись",
            "выбери Альфа и Сервис", "выбери Альфа и Альфа", "выбери машину Атлас 3", "почта Закрытая группа",
            "Бетта, остановись", "Альфа, к точке 45,82", "Альфа, остановись; выстрели куда-нибудь" })
            Check.That(!VoiceControl.Resolve(text, context, out _, out string error) && error.Length > 0,
                $"Unknown identities, unavailable actors, ambiguous points and unsupported speech stay visible: {text}");
        var ambiguous = context with { Actors = ["Альфа", "Бета", "Альфа и Бета"], Eligible = ["Альфа", "Бета", "Альфа и Бета"] };
        Check.That(!VoiceControl.Resolve("выбери Альфа и Бета", ambiguous, out _, out _), "A name matching both a group phrase and two actors is not guessed");
        var collision = context with { Vehicles = ["Атлас", "АТЛАС"] };
        Check.That(!VoiceControl.Resolve("выбери машину Атлас", collision, out _, out _), "Case collisions do not select an arbitrary object");
        Check.That(!VoiceControl.Resolve("Остановись", context with { Actor = "Сервис" }, out _, out _),
            "A selected program without text access cannot receive a voice-prepared directive");

        VoiceControlRequest Parse(string text)
        {
            Check.That(VoiceControl.Resolve(text, context, out var request, out _), $"Supported UI phrase: {text}");
            return request;
        }
    }
}
