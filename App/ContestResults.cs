using System.Collections.Immutable;
using Godot;

namespace Nrtk;

internal sealed record DefenseResult(bool Won, long TimeUs, long DurationUs, long Cost, long Limit,
    MaterialScore Losses, ImmutableArray<(string Vehicle, string Model)> Roster)
{
    public string Verdict => Won ? "Победа" : "Поражение";
    public string Estimate => $"{Cost} из {Limit} кр.";
    public string Models => string.Join(" · ", Roster.Select(r => r.Model));
}

public partial class Battle
{
    private static string ContestRetry(BattleKind kind, bool? attacking = null) => kind switch
    {
        BattleKind.Position when attacking == false =>
            "Измените путь одной машины к кругу. Проверьте, успеет ли она прервать захват.",
        BattleKind.Position =>
            "Измените маршрут к кругу. Сравните, сколько времени атака удерживает позицию без защитников.",
        BattleKind.Elimination when attacking == true =>
            "Измените маршрут одной машины атаки. Сравните, удалось ли уничтожить все защищаемые платформы.",
        BattleKind.Elimination =>
            "Измените маршрут одной машины обороны. Проверьте, уцелеет ли хотя бы одна защищаемая платформа.",
        BattleKind.Flag when attacking == false =>
            "Измените путь к базе обороны. Сравните, доставила ли атака флаг и сколько длился бой.",
        BattleKind.Flag =>
            "Измените маршрут к флагу. Сравните, удалось ли его доставить и сколько длился бой.",
        BattleKind.Endurance when attacking == true =>
            "Измените путь одной машины атаки к кругу. Сравните время сопротивления и потери техники.",
        BattleKind.Endurance =>
            "Измените состав обороны в пределах бюджета. Сравните время сопротивления и потери техники.",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string SurvivalVerdict(GoalBrief goal, Outcome outcome)
    {
        var contest = goal.Contest!;
        string verdict = $"Судья   ·   {outcome.Reason}";
        // Capture takes precedence in Endurance. A win there need not imply any destruction.
        bool captured = contest.Kind == BattleKind.Endurance &&
            contest.Progress.HeldUs >= contest.CaptureSeconds * 1_000_000L;
        bool attackWon = contest.Attacking == outcome.Achieved;
        if (!attackWon || captured) return verdict;

        // A defender may know only its own subset of the protected machines.
        if (!contest.Attacking)
            verdict += $"\nУничтоженные машины из вашей задачи   ·   {string.Join(", ", goal.Vehicles)}";
        return verdict + "\nСудья не указывает причину и место уничтожения.";
    }

    private void ContestFacts(BattleKind kind, string reason, long durationUs, Action<string> title, Action<string> line)
    {
        line(reason);
        string time = kind == BattleKind.Endurance ? "Время сопротивления" : "Время боя";
        title($"{time}   ·   {Seconds(episode.NowUs)} из {Seconds(durationUs)}");
        if (kind != BattleKind.Endurance || episode.PlayerScore is not { } score) return;

        // The final scoreboard is always relative to the budgeted side, even in another role.
        title($"Потери техники и оборудования   /   оборона «{TeamPresentation.Name(score.Side)}»");
        line($"У атаки   ·   {score.Destroyed} кр.");
        line($"У обороны   ·   {score.Lost} кр.");
        line("Каждая деталь учитывается один раз, если её впервые вывел из строя противник. Людей и их труд в кредитах не оценивают. Стоимость потерь не определяет победу.");
    }

    private DefenseResult? previousDefense;

    private void DefenseFigures(RichTextLabel text, DefenseResult? current, long durationUs,
        Action<string> title, Action<string> line)
    {
        var score = episode.PlayerScore!;
        if (current != null && previousDefense is { } previous)
        {
            text.TabStops = [214, 151];
            title($"Оборона до {Seconds(current.DurationUs)}\tЭтот бой\tПредыдущий бой");
            line($"Итог\t{current.Verdict}\t{previous.Verdict}");
            line($"Время сопротивления\t{Seconds(current.TimeUs)}\t{Seconds(previous.TimeUs)}");
            line($"Смета обороны на старте\t{current.Estimate}\t{previous.Estimate}");
            line($"Потери атаки\t{current.Losses.Destroyed} кр.\t{previous.Losses.Destroyed} кр.");
            line($"Потери обороны\t{current.Losses.Lost} кр.\t{previous.Losses.Lost} кр.");
        }
        else
        {
            text.TabStops = [232, 157];
            text.PushColor(Muted);
            text.PushFontSize(14);
            line("\nВремя сопротивления\tПотери атаки\tПотери обороны");
            text.Pop();
            text.Pop();
            text.PushFont(AtlasUi.Display);
            string time = $"{Seconds(episode.NowUs)} из {Seconds(durationUs)}";
            text.PushFontSize(AtlasUi.Display.GetStringSize(time, fontSize: 21).X < 225 ? 21 : 16);
            line($"{time}\t{score.Destroyed} кр.\t{score.Lost} кр.");
            text.Pop();
            text.Pop();
            if (current != null) title($"Смета обороны на старте   ·   {current.Estimate}");
        }
        line($"Оборона · {TeamPresentation.Name(score.Side)}. Стоимость потерь не влияет на победу.");
    }

    private void CaptureTimeline(BattleKind kind, string? actor, Action<string> title, Action<string> line)
    {
        if (kind is not (BattleKind.Position or BattleKind.Endurance)) return;
        var notices = episode.CaptureHistory(actor);
        if (notices.Length == 0)
        {
            line("Нет доступных отметок судьи о захвате.");
            return;
        }

        title("Захват   ·   последние отметки судьи");
        // The first reset may predate the oldest retained start.
        string start = "";
        foreach (var notice in notices)
        {
            string at = Seconds(notice.TimeUs);
            if (notice.Stage == CaptureStage.Started)
            {
                start = $"{at} — начало   →   ";
                continue;
            }
            string result = notice.Stage == CaptureStage.Completed ? "позиция взята" : "сброс";
            line($"{start}{at} — {result}");
            start = "";
        }
        if (start.Length != 0) line(start + "к концу боя захват не завершён");
    }

    // Flag and elimination have no per-vehicle zone evidence. Use only received telemetry.
    private static string LastContestSample(ActorView actor, bool compact = false)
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
        return $"{sample.Vehicle}   ·   замер {(compact ? DebriefText.Clock(sample.SampleUs) : Seconds(sample.SampleUs))}   ·   получено {(compact ? DebriefText.Clock(received.Value) : Seconds(received.Value))}" +
            (old ? "   ·   устарел" : "");
    }
}

public partial class Workshop
{
    internal static string BattleTitle(BattleKind? kind) => PlanKinds.Single(p => p.Kind == kind).Name;

    internal DefenseResult? QuickDefenseResult(Episode played)
    {
        if (!IsQuickDefense(played)) return null;
        // The draft may already be different. Use the lineup and catalog that launched the match.
        var plan = played.Scenario;
        var budget = plan.Budget!;
        var catalog = quickDefenseCatalog ?? supplied;
        var targets = plan.Goals.Single(g => g.Side == budget.Side).Vehicles;
        var roster = plan.Vehicles.Where(v => v.Side == budget.Side && (targets == null || targets.Contains(v.Vehicle))).Select(v =>
        {
            var model = catalog.Builds.Single(b => b.Id == v.BuildId && b.Version == v.Version);
            return (v.Vehicle, model.Origin?.Name ?? model.Id);
        });
        return new(played.Results.Single().Achieved, played.NowUs, plan.DurationUs,
            Prices.Quote(plan, catalog, budget.Side).Total, budget.Limit, played.PlayerScore!, [.. roster]);
    }
}
