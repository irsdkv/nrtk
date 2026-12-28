using System.Collections.Immutable;

namespace Nrtk;

// A side has a shared service, not a collective inbox. Reading the service
// never refreshes an actor's copy or issues a subscription request.
public sealed record SideView(string Side, long NowUs, MapBrief Map, GoalBrief Objective,
    ImmutableArray<BoardRevision> Marks, StockView Stock);

public sealed partial class Episode
{
    public SideView ResearchSide(string side)
    {
        if (PlayerSide != null) throw new InvalidOperationException("Обзор стороны доступен исследователю.");
        if (!sideGoals.TryGetValue(side, out var goal)) throw new ArgumentException("Неизвестная сторона.", nameof(side));
        var service = Scenario.Boards.FirstOrDefault(b => b.Side == side);
        return new(side, NowUs, mapBrief, BriefAt(goal), [.. board.Publications(side)],
            service == null ? StockView.Empty : stock.Ledger(service.Address));
    }
}
