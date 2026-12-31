namespace Nrtk;

// Only the quick match owns this selection. Editable scenarios and loaded saves
// retain their original placement, stock, timing and rules.
internal sealed record EnduranceSelection(Build[] Defenders, int Minutes = 60, int? AttackerCount = null)
{
    public const int SupportCount = 6;
    public int Attackers => AttackerCount ?? 12 + Minutes;
    public int MaximumAttackers => PreparedEndurance.MaxMachines - Defenders.Length - SupportCount;

    public Scenario Prepare(Scenario pass, Catalog catalog) => PreparedEndurance.Create(pass, catalog,
        pass.Goals[1].Side, Defenders, Minutes, Attackers);

    public (Scenario Plan, PriceQuote Quote) Estimate(Scenario pass, Catalog catalog)
    {
        var plan = Prepare(pass, catalog);
        return (plan, Prices.Quote(plan, catalog, plan.Budget!.Side));
    }
}
