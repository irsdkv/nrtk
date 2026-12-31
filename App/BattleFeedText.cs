using System.Text.RegularExpressions;

namespace Nrtk;

internal enum BattleNoticeKind { Mail, Reply, Observation, Event }

// A small display record, never an actor input or a second game-state projection.
internal sealed record BattleNotice(string Key, BattleNoticeKind Kind, long TimeUs, string Source,
    string Title, string Gist, long? SampleUs = null, string? Group = null, int? Order = null,
    long? MailId = null, string? Recipient = null, ObservationSlice? Live = null, string? Detail = null,
    BattleFeedLane Lane = BattleFeedLane.Common, string? SourceCaption = null, bool GoalEvent = false);

internal static class BattleFeedText
{
    internal static string OperatorStage(OperatorOrderStage stage) => stage switch
    {
        OperatorOrderStage.Sent => "отправлено", OperatorOrderStage.Delivered => "доставлено",
        OperatorOrderStage.Accepted => "принято к работе", OperatorOrderStage.Rejected => "отклонено",
        OperatorOrderStage.Running => "выполняется", OperatorOrderStage.Completed => "выполнено",
        OperatorOrderStage.Impossible => "невыполнимо", OperatorOrderStage.Cancelled => "отменено",
        OperatorOrderStage.Superseded => "заменено другим поручением", _ => stage.ToString()
    };

    internal static string Preview(string text) => string.Join(" ", text.Split((char[]?)null,
        StringSplitOptions.RemoveEmptyEntries));

    internal static string CommonPreview(BattleNotice notice) => notice.GoalEvent
        ? notice.Gist : $"{notice.Title}: {notice.Gist}";

    internal static BattleNotice Mail(InboxItem mail, string actor)
    {
        string title = "Письмо", gist = Preview(mail.Text ?? "Передана отметка положения");
        if (mail.Forwarded is { } estimate &&
            (string.IsNullOrWhiteSpace(mail.Text) || mail.Text == "Отметка наблюдателя"))
        {
            title = "Отметка";
            gist = $"X {estimate.Estimate.X:0.0}  Y {estimate.Estimate.Y:0.0} м ±{estimate.ErrorM:0.0} м";
        }
        return new($"mail/{mail.Id}", BattleNoticeKind.Mail, mail.ReceivedUs, mail.Sender, title, gist,
            mail.Forwarded?.SampleUs ?? mail.CreatedUs, MailId: mail.Id, Recipient: actor);
    }

    internal static BattleNotice? Event(Entry e, bool research)
    {
        string key = $"event/{e.Order}";
        BattleNotice Notice(BattleNoticeKind kind, string title, string? gist = null, long? sample = null,
            string? group = null) => new(key, kind, e.TimeUs, e.Source, title, Preview(gist ?? e.Detail),
                sample, group, e.Order, Recipient: e.Audience);
        if (e.Report is { } report)
        {
            string receipts = $"Замер {DebriefText.Clock(report.SampleUs)} · получено {DebriefText.Clock(e.TimeUs)}\n" +
                "Цепочка: " + string.Join(" → ", report.Receipts.Select(r => $"{r.Actor} ({DebriefText.Clock(r.ReceivedUs)})"));
            if (report.Observation is { Observations.Length: > 0 } observation)
                return Event(e with { Report = null, Live = observation }, research) is { } notice
                    ? notice with { Detail = receipts } : null;
            var stage = report.Fact?.OperatorStatus?.Stage ?? report.Fact?.OperatorOrder?.Stage;
            if (stage is { } status)
            {
                string id = report.Fact!.OperatorStatus?.Id ?? report.Fact.OperatorOrder!.Order.Id;
                long revision = report.Fact.OperatorStatus?.Revision ?? report.Fact.OperatorOrder!.Order.Revision;
                string gist = $"{id}, ред. {revision} · {OperatorStage(status)}";
                if (status is OperatorOrderStage.Delivered or OperatorOrderStage.Accepted or OperatorOrderStage.Running)
                    gist += ". Завершение ещё не подтверждено.";
                return Notice(BattleNoticeKind.Reply, "Доклад по поручению", gist, report.SampleUs,
                    "command-order/" + report.Source + "/" + id) with { Detail = gist + "\n" + receipts + "\n" + report.Fact.Detail };
            }
            if (report.Telemetry is { } telemetry)
                return Notice(BattleNoticeKind.Event, "Донесение о состоянии", $"«{telemetry.Vehicle}» · получен снимок состояния.",
                    report.SampleUs, "command-telemetry/" + telemetry.Vehicle) with { Detail = receipts };
            if (report.Fact is { } fact)
                return Notice(BattleNoticeKind.Event, "Доклад", fact.Detail, report.SampleUs,
                    "command-fact/" + report.Kind + "/" + report.Source) with { Detail = fact.Detail + "\n" + receipts };
            return null;
        }
        if (e.Live is { Observations.Length: > 0 } slice)
        {
            var observation = slice.Observations.FirstOrDefault(o => !o.Environmental) ?? slice.Observations[0];
            string channel = observation.Channel switch
            {
                SensorChannel.Visual => "Камера", SensorChannel.Heat => "Тепло", SensorChannel.Sound => "Звук",
                SensorChannel.Vibration => "Вибрация", SensorChannel.Radio => "Радио", SensorChannel.Radar => "Радар",
                SensorChannel.Rangefinder => "Дальномер", _ => "Лидар"
            };
            string gist = observation.Channel == SensorChannel.Radio ? "Радиосигнал · передатчик и сторона неизвестны" :
                observation.Type ?? (observation.Environmental ? "Сигнал среды · тип неизвестен" : "Контакт · тип неизвестен");
            gist += observation.Area != null ? " · есть оценка места" :
                observation.Sector != null ? " · известно направление" : " · место неизвестно";
            if (slice.Observations.Length > 1) gist += $" · ещё {slice.Observations.Length - 1}";
            return Notice(BattleNoticeKind.Observation, channel, gist, observation.SampleUs, "live/" + e.Source) with { Live = slice };
        }
        if (e.Kind == "mail") return research ? Notice(BattleNoticeKind.Mail, "Письмо") : null;
        if (e.Kind == "telemetry")
        {
            if (e.CommandId != null)
            {
                // Remove display counters only; this text never decides whether an action happened.
                string gist = Regex.Replace(e.Detail, @"^Снимок №\d+\s*·\s*", "");
                gist = Regex.Replace(gist, @"^№\d+\s+", "");
                return Notice(BattleNoticeKind.Reply, "Ответ машины в снимке", gist) with
                    { Key = $"reply/{e.Source}/{e.CommandId.Value}" };
            }
            return e.Change is { } change ? Notice(BattleNoticeKind.Event, "Получены показания", change.Detail,
                change.SampleUs) : null;
        }
        if (e.Request is { } request)
        {
            string action = request.Function == FunctionKind.Drive ? request.Ground switch
            {
                GroundOrder.Stop => "Запрошен стоп", GroundOrder.Off => "Запрошено выключение привода",
                _ => "Запрошен маршрут"
            } : "Запрос к машине";
            return Notice(BattleNoticeKind.Event, action, $"«{request.Vehicle}». Это ещё не ответ машины.");
        }
        if (e.Kind is "refused" or "action-refused" or "control-answer" or "unconfirmed" or
            "program-error" or "technical-end" or "task" or "assignment-notice" or "control-refused")
            return Notice(BattleNoticeKind.Reply, e.Kind switch
            {
                "unconfirmed" => "Нет подтверждения", "program-error" or "technical-end" => "Сбой программы",
                "task" => "Ответ по задаче", "assignment-notice" => "Изменение назначения", _ => "Получен отказ"
            }, group: e.Kind + "/" + e.Source);
        if (!research) return null;
        return e.Kind switch
        {
            "accepted" => Notice(BattleNoticeKind.Reply, "Машина приняла команду"),
            "effect.hit" => Notice(BattleNoticeKind.Event, "Зафиксировано попадание"),
            "effect.miss" => Notice(BattleNoticeKind.Event, "Воздействие без попадания"),
            "depleted" => Notice(BattleNoticeKind.Event, "Ресурс исчерпан"),
            "position" or "flag" => Notice(BattleNoticeKind.Event, "Событие цели") with { GoalEvent = true },
            "work.done" or "service-report" => Notice(BattleNoticeKind.Event, "Результат работы"),
            _ => null
        };
    }
}
