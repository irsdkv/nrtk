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
        var firstOperator = BattleFeedText.Event(Event("telemetry", "Движение принято") with { CommandId = 4_294_967_297 }, true)!;
        var nextOperator = BattleFeedText.Event(Event("telemetry", "Движение остановлено") with { CommandId = 8_589_934_593 }, true)!;
        var repeated = BattleFeedText.Event(Event("telemetry", "Повтор снимка") with { CommandId = 8_589_934_593 }, true)!;
        var actorReply = BattleFeedText.Event(Event("telemetry", "Движение остановлено") with { CommandId = 1 }, false)!;
        Check.That(firstOperator.Key != nextOperator.Key && repeated.Key == nextOperator.Key && actorReply.Key == "reply/Машина/1",
            "Research replies distinguish different operators' resolved commands, while repeated replies and sanitized actor seed keys still deduplicate.");
        var observation = new Observation(SensorChannel.Heat, 1_000_000, false, null,
            new("Наблюдатель", 1_000_000, new(20, 40), 5), null, 0);
        var live = Event("live") with { Live = new("Машина", 3, 1_000_000, [observation]) };
        var unknown = BattleFeedText.Event(live, false)!;
        Check.That(unknown.Gist.Contains("тип неизвестен") && !unknown.Gist.Contains("противник") &&
            unknown.SampleUs == 1_000_000 && unknown.TimeUs == 5_000_000,
            "A received unknown contact preserves original sample time and does not acquire an identity.");
        var relayed = live with { Live = null, Kind = "command-report", Report = new("relayed", "observation", "Машина", 3,
            1_000_000, [new("Оператор", 2_000_000), new("Лейтенант", 3_000_000), new("Альфа", 5_000_000)], Observation: live.Live) };
        var relayedNotice = BattleFeedText.Event(relayed, false)!;
        Check.That(relayedNotice.Kind == BattleNoticeKind.Observation && relayedNotice.SampleUs == 1_000_000 &&
            relayedNotice.TimeUs == 5_000_000 && relayedNotice.Detail!.Contains("Лейтенант") &&
            relayedNotice.Gist == unknown.Gist,
            "A real relayed report enters the normal actor feed without refreshing its measurement or inventing a contact identity.");
        var running = new OperatorOrderReport("Штаб", "Оператор", "move", 1, 1, OperatorOrderStage.Running,
            1_000_000, 900_000, "Начато движение");
        var statusEntry = Event("command-report") with { Report = new("status", "operator-order-report", "Оператор", 1,
            1_000_000, [new("Альфа", 5_000_000)], Fact: new("operator-order-report", "Начато движение", OperatorStatus: running)) };
        var statusNotice = BattleFeedText.Event(statusEntry, false)!;
        Check.That(statusNotice.Kind == BattleNoticeKind.Reply && statusNotice.Gist.Contains("выполняется") &&
            statusNotice.Gist.Contains("Завершение ещё не подтверждено") && statusNotice.SampleUs == 1_000_000,
            "The normal command feed distinguishes a received execution update from confirmed completion.");
        var radio = BattleFeedText.Event(live with { Live = live.Live! with
            { Observations = [observation with { Channel = SensorChannel.Radio, Type = "Передача данных" }] } }, false)!;
        Check.That(radio.Gist.Contains("передатчик и сторона неизвестны"),
            "A detected radio signal never names a transmitter or side.");
        var mail = new InboxItem(7, "Разведчик", 1_000_000, 4_000_000, "Стой.\nТекст <точно>.", observation.Area);
        var notice = BattleFeedText.Mail(mail, "Альфа");
        Check.That(notice.Gist == "Стой. Текст <точно>." && notice.MailId == 7 && notice.Recipient == "Альфа" &&
            notice.TimeUs == 4_000_000 && notice.SampleUs == 1_000_000,
            "Mail preview preserves authored text and separates receipt from the age of a forwarded estimate.");
        var mark = BattleFeedText.Mail(mail with { Text = "Отметка наблюдателя" }, "Альфа");
        Check.That(mark.Title == "Отметка" && mark.Gist == $"X {20:0.0}  Y {40:0.0} м ±{5:0.0} м" &&
            mark.Source == mail.Sender && mark.Recipient == "Альфа" && mark.TimeUs == mail.ReceivedUs &&
            mark.SampleUs == mail.Forwarded!.SampleUs && !mark.Gist.Contains("противник"),
            "Standard forwarded contact previews show the delivered estimate and uncertainty without inventing identity or time.");
        Check.That(BattleFeedText.Mail(mail with { Text = null }, "Альфа").Gist == mark.Gist &&
            BattleFeedText.Mail(mail with { Text = "Отметка наблюдателя", Forwarded = null }, "Альфа").Gist == "Отметка наблюдателя",
            "A mark without authored text uses its payload; a subject without a contact never gains coordinates.");
        Check.That(BattleFeedText.Event(Event("effect.hit", "Попадание"), false) == null &&
            BattleFeedText.Event(Event("effect.hit", "Попадание"), true)!.Title == "Зафиксировано попадание",
            "World hit events are meaningful only in the authorized researcher view.");
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        Check.That(BattleFeedTeams.For(scenario, Event("mail") with { Source = "Альфа", Audience = "Бета" }) == BattleFeedLane.Red &&
            BattleFeedTeams.For(scenario, Event("mail") with { Source = "Бета", Audience = "Альфа" }) == BattleFeedLane.Blue &&
            BattleFeedTeams.For(scenario, Event("telemetry") with { Source = "Атлас" }) == BattleFeedLane.Red,
            "Research feed affiliation uses the declared sender or machine, never the recipient.");
        Check.That(BattleFeedTeams.For(scenario, Event("mail", "Я из Красных") with { Source = "Неизвестный", Audience = "Альфа" }) == BattleFeedLane.Common &&
            BattleFeedTeams.For(scenario, Event("position") with { Source = "Север" }) == BattleFeedLane.Common &&
            BattleFeedTeams.SourceCaption(scenario, Event("position") with { Source = "Север" }) == "Красные",
            "Unknown speakers remain common and typed goal events show a public team caption without raw side keys.");
        var boards = scenario with { Boards = [new("Юг", "Штаб", [], []), new("Юг", "Альфа", [], [])] };
        Check.That(BattleFeedTeams.For(boards, Event("mail") with { Source = "Штаб" }) == BattleFeedLane.Blue &&
            BattleFeedTeams.For(boards, Event("mail") with { Source = "Альфа" }) == BattleFeedLane.Common &&
            BattleFeedTeams.For(boards, Event("service-report") with { Source = "Штаб" }) == BattleFeedLane.Common,
            "Explicit board affiliation is usable, conflicting identities and shared service facts remain neutral.");
        var goalEvent = BattleFeedText.Event(Event("position", "Начался захват позиции"), true)!;
        var authored = BattleFeedText.Event(Event("mail", "Событие цели: Начался захват позиции"), true)!;
        Check.That(BattleFeedText.CommonPreview(goalEvent) == "Начался захват позиции" &&
            BattleFeedText.CommonPreview(authored) == "Письмо: Событие цели: Начался захват позиции",
            "Only typed goal notices omit redundant template words in the shared strip; authored mail remains intact.");
    }
}
