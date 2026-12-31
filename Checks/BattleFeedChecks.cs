namespace Nrtk;

static class BattleFeedChecks
{
    public static void Run()
    {
        Entry Event(string kind, string detail = "") => new(5_000_000, 2, kind, "Машина", detail, null, "Альфа");
        Check.That(BattleFeedText.Event(Event("telemetry", "Снимок №42"), false) == null &&
            BattleFeedText.Event(Event("decision", "Жду"), false) == null &&
            BattleFeedText.Event(Event("ack", "Получено"), false) == null,
            "Unchanged telemetry, idle decisions and delivery ACKs do not drown out reports.");
        var reply = BattleFeedText.Event(Event("telemetry", "Снимок №42 · №8 Маршрут принят") with { CommandId = 8 }, false)!;
        Check.That(reply.Kind == BattleNoticeKind.Reply && reply.Title == "Ответ машины в снимке" &&
            reply.Gist == "Маршрут принят" && !reply.Gist.Contains("достиг"),
            "A delivered acceptance remains a machine reply and never becomes achieved movement.");
        var observation = new Observation(SensorChannel.Heat, 1_000_000, false, null,
            new("Наблюдатель", 1_000_000, new(20, 40), 5), null, 0);
        var live = Event("live") with { Live = new("Машина", 3, 1_000_000, [observation]) };
        var unknown = BattleFeedText.Event(live, false)!;
        Check.That(unknown.Gist.Contains("тип неизвестен") && !unknown.Gist.Contains("противник") &&
            unknown.SampleUs == 1_000_000 && unknown.TimeUs == 5_000_000,
            "A received unknown contact preserves original sample time and does not acquire an identity.");
        var radio = BattleFeedText.Event(live with { Live = live.Live! with
            { Observations = [observation with { Channel = SensorChannel.Radio, Type = "Передача данных" }] } }, false)!;
        Check.That(radio.Gist.Contains("передатчик и сторона неизвестны"),
            "A detected radio signal never names a transmitter or side.");
        var mail = new InboxItem(7, "Разведчик", 1_000_000, 4_000_000, "Стой.\nТекст <точно>.", observation.Area);
        var notice = BattleFeedText.Mail(mail, "Альфа");
        Check.That(notice.Gist == "Стой. Текст <точно>." && notice.MailId == 7 && notice.Recipient == "Альфа" &&
            notice.TimeUs == 4_000_000 && notice.SampleUs == 1_000_000,
            "Mail preview preserves authored text and separates receipt from the age of a forwarded estimate.");
        Check.That(BattleFeedText.Event(Event("effect.hit", "Попадание"), false) == null &&
            BattleFeedText.Event(Event("effect.hit", "Попадание"), true)!.Title == "Зафиксировано попадание",
            "World hit events are meaningful only in the authorized researcher view.");
    }
}
