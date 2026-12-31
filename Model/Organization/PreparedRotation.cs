namespace Nrtk;

// AtUs starts the request. Preparation, transport and admission still take their own time.
public sealed record ReserveDispatch(string Vehicle, long AtUs);

public static class PreparedRotation
{
    public const string Scope = "резерв техники";

    // The roster owns actors, controls, loadouts and receiving poses. Host this finite
    // external source on an existing endpoint, with its ordinary reachability and power.
    public static Scenario Compose(Scenario basis, string warehouse, string author, string terminal,
        ReserveDispatch[] dispatches, long preparationUs, long transportUs)
    {
        if (dispatches.Length == 0) return basis;
        var actor = basis.Actors.Single(a => a.Actor == author);
        var host = basis.Terminals.Single(t => t.Id == terminal);
        string hostSide = host.Station?.Side ?? basis.SideOf(host.Vehicle);
        if (hostSide != actor.Side || dispatches.Any(d => basis.SideOf(d.Vehicle) != actor.Side))
            throw new InvalidDataException("Склад, распорядитель и резервная техника должны принадлежать одной стороне.");

        return basis with
        {
            Terminals = [.. basis.Terminals.Select(t => t == host
                ? t with { Addresses = [.. t.Addresses ?? [], warehouse] } : t)],
            Boards = [.. basis.Boards, new(actor.Side, warehouse, [], [])],
            Permissions = [.. basis.Permissions,
                new(new(author, PermissionKind.IssueStock, warehouse, Scope: Scope))],
            Stock = [.. basis.Stock, .. dispatches.Select(d =>
                new StockItem(d.Vehicle, warehouse, Scope, StockKind.Equipment))],
            SupplyRoutes = [.. basis.SupplyRoutes, .. dispatches.Select(d =>
                new SupplyRoute(warehouse, d.Vehicle, true, 1, preparationUs, transportUs))],
            Deliveries = [.. basis.Deliveries, .. dispatches.Select(d =>
                new ScheduledDelivery(d.AtUs, author,
                    new($"{warehouse} · {d.Vehicle}", warehouse, d.Vehicle, d.Vehicle)))]
        };
    }
}
