using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    // Null means first entry. An empty list is a choice, including after a tab detour.
    private List<Build>? defenseRoster;

    private void ShowBudget(string name, Scenario preset, Build? selected = null)
    {
        var budget = preset.Budget!;
        var options = ContestPresets.DefenseOptions(supplied);
        var roster = defenseRoster ??= preset.Vehicles.Where(v => v.Side == budget.Side)
            .Select(v => options.Single(b => b.Id == v.BuildId && b.Version == v.Version)).ToList();
        selected ??= roster.FirstOrDefault() ?? options[0];
        var plan = roster.Count == 0 ? null : ContestPresets.Create(Battle.ReadPreset("pass"), supplied,
            BattleKind.Endurance, budget.Side, [.. roster]);
        var quote = plan == null ? new PriceQuote([], budget.Limit) : Prices.Quote(plan, supplied, budget.Side);
        long left = budget.Limit - quote.Total;

        ModePage("Состав и бюджет", $"Оборона · {budget.Side}   /   Готовые сборки из парка. Цены в игровых кредитах на один бой.",
            () => ShowMission(name, preset), "К задаче");
        ModeText(modes, "Машина и оснащение", 36, 165, 336, 34, 15, true, A.Muted);
        ModeText(modes, "Цена", 394, 165, 70, 34, 15, true, A.Muted);
        ModeText(modes, "Количество", 473, 165, 123, 34, 15, true, A.Muted);
        ModeText(modes, "Сумма", 622, 165, 76, 34, 15, true, A.Muted);
        int y = 204;
        foreach (var build in options)
        {
            int count = roster.Count(b => b == build);
            long price = Prices.Quote(build).Total;
            string model = build.Origin!.Name;
            bool current = build == selected;
            var row = A.Place(modes, A.ActionButton("", () => ShowBudget(name, preset, build),
                current ? A.Teal : A.Rule, A.Ink), 24, y, 674, 85);
            row.Name = "Option" + build.Origin.SourceId;
            row.AccessibilityName = row.TooltipText = $"{Caption(build)} · из чего складывается цена";
            int border = current ? 2 : 1;
            A.Place(row, new ColorRect { Color = current ? new("e1eee2") : A.White, MouseFilter = MouseFilterEnum.Ignore },
                border, border, 674 - 2 * border, 85 - 2 * border);
            A.Place(row, MachinePortrait.Create(build), 9, 5, 98, 75);
            ModeText(row, model, 119, 11, 242, 32, 17, true, current ? A.Teal : A.Ink);
            ModeText(row, $"{build.Drive.SpeedMps:0.#} м/с   ·   " + (build.Assembly.Charges == 0
                ? "без орудия" : $"зарядов — {build.Assembly.Charges}"), 119, 43, 246, 29, 15, tint: A.Muted);
            ModeText(row, $"{price}", 370, 0, 62, 85);
            ModeText(row, $"{count}", 484, 0, 45, 85, 17, true).HorizontalAlignment = HorizontalAlignment.Center;
            ModeText(row, $"{count * price}", 598, 0, 73, 85, 17, true);
            void Change(bool add)
            {
                if (add) roster.Add(build);
                else roster.Remove(build);
                ShowBudget(name, preset, build);
            }
            var minus = A.Place(modes, A.ActionButton("−", () => Change(false), A.Deep), 467, y + 22, 41, 41);
            var plus = A.Place(modes, A.ActionButton("+", () => Change(true), A.Deep), 553, y + 22, 41, 41);
            minus.Name = "Remove" + build.Origin.SourceId;
            plus.Name = "Add" + build.Origin.SourceId;
            minus.AccessibilityName = minus.TooltipText = $"Убрать · {model}";
            plus.AccessibilityName = plus.TooltipText = $"Добавить · {model}";
            minus.Disabled = count == 0;
            plus.Disabled = roster.Count == 3;
            y += 92;
        }

        ModeText(modes, "Выберите строку, чтобы увидеть цену оборудования и запаса. Люди в смету не входят. Состав подтверждается при открытии боя на паузе.",
            24, 670, 674, 63, 16, tint: A.Muted);

        const int x = 722, w = 414;
        A.Place(modes, new ColorRect { Color = A.Pale }, x, 169, w, 516);
        ModeText(modes, $"Бюджет обороны   ·   {budget.Limit} кр.", x + 17, 179, 380, 33, 18, true);
        A.Place(modes, new ColorRect { Color = A.Rule }, x + 18, 222, 378, 9);
        A.Place(modes, new ColorRect { Color = quote.Affordable ? A.Teal : A.Rust },
            x + 18, 222, (int)Math.Min(378, quote.Total * 378 / budget.Limit), 9);
        ModeText(modes, "Потрачено", x + 17, 243, 170, 24, 15, tint: A.Muted);
        ModeText(modes, left < 0 ? "Не хватает" : "Остаётся", x + 219, 243, 177, 24, 15, tint: A.Muted);
        ModeText(modes, $"{quote.Total} кр.", x + 17, 266, 180, 40, 28).Name = "RosterTotal";
        ModeText(modes, $"{Math.Abs(left)} кр.", x + 218, 266, 178, 40, 28, tint: left < 0 ? A.Rust : A.Teal);
        ModeText(modes, $"Стартовые места   ·   {roster.Count} из 3", x + 17, 312, 380, 28, 16, true);
        var lineup = plan?.Vehicles.Where(v => v.Side == budget.Side)
            .Select((v, i) => $"{v.Vehicle}   /   {roster[i].Origin!.Name}");
        ModeText(modes, lineup == null ? "Машины не выбраны" : string.Join("\n", lineup), x + 17, 344, 380, 75, 15)
            .VerticalAlignment = VerticalAlignment.Top;

        var unit = Prices.Quote(selected);
        ModeText(modes, $"{selected.Origin!.Name}   ·   {unit.Total} кр. за шт.", x + 17, 420, 380, 29, 16, true);
        var lines = A.Place(modes, new RichTextLabel { Name = "UnitCosts", SelectionEnabled = true },
            x + 18, 455, 378, 128);
        lines.AddThemeFontOverride("normal_font", A.Body);
        lines.AddThemeFontSizeOverride("normal_font_size", 15);
        lines.AddThemeColorOverride("default_color", A.Ink);
        lines.AddText(string.Join("\n", unit.Lines.Select(line => $"{line.Detail}   ·   {line.Amount} кр.")));

        string hint = plan == null ? "Для обороны нужна хотя бы одна машина. Добавьте её кнопкой «+»."
            : left < 0 ? $"Сократите расходы хотя бы на {-left} кр. Сначала уберите одну машину кнопкой «−»."
            : roster.Count == 3 ? "Все места заняты. Для замены сначала уберите одну машину."
            : left < unit.Total ? $"На ещё одну такую машину не хватает {unit.Total - left} кр. С этим составом можно начать бой."
            : $"Ещё одна такая машина обойдётся в {unit.Total} кр. Останется {left - unit.Total} кр.";
        bool ready = plan != null && quote.Affordable;
        A.Place(modes, new ColorRect { Color = ready ? new("d7e5d7") : new("f2d9c7") }, x + 13, 594, 388, 79);
        ModeText(modes, hint, x + 24, 596, 365, 75, 15, tint: ready ? A.Ink : A.Rust).Name = "BudgetHint";
        ModeActions(name, ready ? plan : null, x, 698, w);
    }
}
