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
