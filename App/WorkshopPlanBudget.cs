using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private PriceQuote PlanQuote(Scenario plan, string team) =>
        Prices.Quote(plan, new(supplied.Format, ReadyBuilds), team);

    private static string PlanTotal(PriceQuote quote) => quote.Remaining switch
    {
        null => $"{quote.Total} кр.",
        < 0 => $"{quote.Total} / {quote.Limit} кр. · не хватает {-quote.Remaining}",
        _ => $"{quote.Total} / {quote.Limit} кр. · остаток {quote.Remaining}"
    };

    // A draft can still refer to a missing build or incompatible initial stock.
    // Keep the picker usable while the player repairs it.
    private static string PreviewCost(Func<string> describe)
    {
        try { return describe(); }
        catch (Exception e) when (e is InvalidDataException or ArithmeticException or ArgumentException)
        {
            return $"Нет расчёта · {e.Message}";
        }
    }

    private string AssignmentCost(Placement? current, Build build, Scenario next) => PreviewCost(() =>
    {
        string team = current?.Side ?? Side;
        var before = PlanQuote(scenario, team);
        var after = current == null
            ? new PriceQuote([.. before.Lines, .. Prices.Quote(build).Lines], before.Limit)
            : PlanQuote(next, team);
        return $"«{team}» · {before.Total} кр. → {PlanTotal(after)} ({after.Delta(before):+0;-0;0} кр.)";
    });

    private void PlanCostButton(Budget budget)
    {
        bool? affordable = null;
        string amount = PreviewCost(() =>
        {
            var quote = PlanQuote(scenario, budget.Side);
            affordable = quote.Affordable;
            return PlanTotal(quote);
        });
        var button = Link($"Смета · {budget.Side}  ›\n{(affordable == null ? "Нет расчёта" : amount)}", ShowPlanCosts, 538, 375, 246, 42);
        if (affordable == null) button.TooltipText = amount;
        button.Name = "PlanCosts";
        button.AddThemeFontSizeOverride("font_size", 14);
        A.Paint(button, affordable == true ? AtlasAction.Secondary : AtlasAction.Danger);
    }

    private void ShowPlanCosts()
    {
        var dialog = new AcceptDialog { Title = "Состав и бюджет · кредиты на один бой", OkButtonText = "Закрыть" };
        var body = A.DialogText(645, 465);
        body.Name = "PlanCostLines";
        body.AddText("Учтены машины на карте и в резерве, оборудование и запас. Люди в смету не входят.\n");
        foreach (var goal in scenario.Goals.OrderBy(g => g.Side != scenario.Budget!.Side))
        {
            body.AddText($"\n{goal.Side} · " + PreviewCost(() =>
            {
                var quote = PlanQuote(scenario, goal.Side);
                return PlanTotal(quote) + "\n" + string.Join("\n", quote.Lines.Select(line =>
                    $"{line.Item} · {line.Detail} — {line.Amount} кр."));
            }) + "\n");
        }
        A.ShowDialog(this, dialog, body);
    }
}
