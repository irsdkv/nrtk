namespace Nrtk;

public partial class Battle
{
    private static string ContestRetry(BattleKind kind) => kind switch
    {
        BattleKind.Position => "Измените маршрут к кругу. Сравните, сколько времени атака удерживает позицию без защитников.",
        BattleKind.Elimination => "Измените маршрут одной машины. Проверьте, уцелеет ли хотя бы одна защищаемая платформа.",
        BattleKind.Flag => "Сравните время подхода к флагу. После подбора проверьте, ведёт ли маршрут на базу атаки.",
        BattleKind.Endurance => "Измените состав обороны в пределах бюджета. Сравните время сопротивления и потери техники.",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private void ContestFacts(BattleKind kind, string reason, long durationUs, Action<string> title, Action<string> line)
    {
        line(reason);
        string time = kind == BattleKind.Endurance ? "Время сопротивления" : "Время боя";
        title($"{time}   ·   {Seconds(episode.NowUs)} из {Seconds(durationUs)}");
        if (kind != BattleKind.Endurance || episode.PlayerScore is not { } score) return;

        // The final scoreboard is always relative to the budgeted side, even in another role.
        title($"Потери техники и оборудования   /   оборона «{score.Side}»");
        line($"У атаки   ·   {score.Destroyed} кр.");
        line($"У обороны   ·   {score.Lost} кр.");
        line("Каждая деталь учитывается один раз, если её впервые вывел из строя противник. Людей и их труд в кредитах не оценивают. Стоимость потерь не определяет победу.");
    }

    // Flag and elimination have no per-vehicle zone evidence. Use only received telemetry.
    private static string LastContestSample(ActorView actor)
    {
        var sample = actor.Self;
        var received = actor.SelfReceivedUs;
        foreach (var peer in actor.Peers)
            if (received == null || peer.ReceivedUs > received)
            {
                sample = peer.State;
                received = peer.ReceivedUs;
            }
        if (sample == null || received == null) return "Телеметрия не получена.";
        bool old = actor.NowUs - sample.SampleUs >= actor.Assignment!.MaxAgeUs;
        return $"{sample.Vehicle}   ·   замер {Seconds(sample.SampleUs)}   ·   получено {Seconds(received.Value)}" +
            (old ? "   ·   устарел" : "");
    }
}
