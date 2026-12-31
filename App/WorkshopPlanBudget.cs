using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

internal sealed record AssignmentEstimate(string Team, PriceQuote Before, PriceQuote After, long? Current, long Selected);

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

    private AssignmentEstimate AssignmentPrices(Placement? current, Build build, Scenario next)
    {
        string team = current == null ? Side : scenario.SideOf(current.Vehicle);
        var before = PlanQuote(scenario, team);
        var selected = Prices.Quote(build, current);
        var after = current == null
            ? new PriceQuote([.. before.Lines, .. selected.Lines], before.Limit)
            : ReferenceEquals(next, scenario) ? before : PlanQuote(next, team);
        long? previous = current != null && PinnedBuild(current) is { } pin ? Prices.Quote(pin, current).Total : null;
        return new(team, before, after, previous, selected.Total);
    }

    private void PlanCostButton(Budget budget, PriceQuote? quote, string detail)
    {
        string amount = quote == null ? "Нет расчёта" : quote.Limit is { } limit
            ? $"{quote.Total} / {limit} кр." : $"{quote.Total} кр.";
        var button = Link($"Смета · {TeamPresentation.Name(budget.Side)}  ›\n{amount}", ShowPlanCosts, 632, 702, 243, 46);
        button.TooltipText = $"Смета текущего плана · {TeamPresentation.Name(budget.Side)}\n{detail}\nМашины, оборудование и запас на один бой.";
        button.Name = "PlanCosts";
        button.AddThemeFontSizeOverride("font_size", 14);
        A.Paint(button, quote?.Affordable == true ? AtlasAction.Secondary : AtlasAction.Danger);
    }

    private void RefreshEditorBudget()
    {
        editorLaunch.Disabled = planNumberVoice.Busy;
        editorLaunch.TooltipText = "";
        if (!planEditor.Visible || scenario.Budget is not { } budget) return;
        _ = PreviewCost(() =>
        {
            var quote = PlanQuote(scenario, budget.Side);
            if (quote.Affordable) return "";
            editorLaunch.Disabled = true;
            string message = $"«{TeamPresentation.Name(budget.Side)}» · {PlanTotal(quote)}. Уменьшите состав или запас и примените правки.";
            editorLaunch.TooltipText = message;
            if (status.Text.Length == 0 || status.Text == PlanCheckMessage) Alert(message, true);
            return "";
        });
    }

    private void ShowPlanCosts()
    {
        var dialog = new AcceptDialog { Title = "Состав и бюджет · кредиты на один бой", OkButtonText = "Закрыть" };
        var body = A.DialogText(645, 465);
        body.Name = "PlanCostLines";
        body.AddText("Учтены машины на карте и в резерве, оборудование и запас. Люди в смету не входят.\n");
        foreach (var goal in scenario.Goals.OrderBy(g => g.Side != scenario.Budget!.Side))
        {
            body.AddText($"\n{TeamPresentation.Name(goal.Side)} · " + PreviewCost(() =>
            {
                var quote = PlanQuote(scenario, goal.Side);
                return PlanTotal(quote) + "\n" + string.Join("\n", quote.Lines.Select(line =>
                    $"{line.Item} · {line.Detail} — {line.Amount} кр."));
            }) + "\n");
        }
        A.ShowDialog(this, dialog, body);
    }
}
