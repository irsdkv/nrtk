using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    // Null means first entry. An empty list is a choice, including after a tab detour.
    private List<Build>? defenseRoster;

    // Restart reuses this scenario. A loaded save or a launch from setup has its own.
    private Scenario? quickDefense;

    internal bool IsQuickDefense(Episode played) => played.Finished && ReferenceEquals(quickDefense, played.Scenario)
        && played.Scenario.Budget is { } budget && played.PlayerSide == budget.Side;

    internal bool CanChangeDefense(Episode played) => IsQuickDefense(played) && defenseRoster != null
        && played.Scenario.Vehicles.Where(v => v.Side == played.PlayerSide).Select(v => (v.BuildId, v.Version))
            .SequenceEqual(defenseRoster.Select(b => (b.Id, b.Version)));

    internal void ChangeDefense(Scenario original, Action results, Action<Episode> launched)
    {
        string name = PlanKinds.Single(p => p.Kind == BattleKind.Endurance).Name;
        ShowBudget(name, original, retry: (() => { Go(AtlasPage.Session); results(); }, launched));
    }

    private void ShowBudget(string name, Scenario preset, Build? selected = null,
        (Action Back, Action<Episode> Launched)? retry = null)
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
            retry?.Back ?? (() => ShowMission(name, preset)), retry == null ? "К задаче" : "К итогам");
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
            var row = A.Place(modes, A.ActionButton("", () => ShowBudget(name, preset, build, retry),
                current ? A.Teal : A.Rule, A.Ink), 24, y, 674, 85);
            row.Name = "Option" + build.Origin.SourceId;
            row.AccessibilityName = row.TooltipText = $"{Caption(build)} · из чего складывается цена";
            int border = current ? 2 : 1;
            A.Place(row, new ColorRect { Color = current ? new("e1eee2") : A.White, MouseFilter = MouseFilterEnum.Ignore },
                border, border, 674 - 2 * border, 85 - 2 * border);
            A.Place(row, MachinePortrait.Create(build), 9, 5, 98, 75);
            ModeText(row, model, 119, 5, 246, 26, 17, true, current ? A.Teal : A.Ink);
            string role = build.PayloadOptions() switch
            {
                [] => "Разведка · без орудия",
                [{ Effect.Impact: { RadiusM: > 0, DamagePerEnergy: > 0 } } load] =>
                    $"Огонь по площади · зарядов {load.Charges}",
                var loads => $"Зарядов — {loads.Sum(p => p.Charges)}"
            };
            ModeText(row, role, 119, 31, 246, 24, 15);
            ModeText(row, $"до {EquipmentCatalog.SpeedLimits(build).Fitted:0.##} м/с · обзор до {build.Camera.RangeMeters} м",
                119, 55, 246, 24, 15, tint: A.Muted);
            ModeText(row, $"{price}", 370, 0, 62, 85);
            ModeText(row, $"{count}", 484, 0, 45, 85, 17, true).HorizontalAlignment = HorizontalAlignment.Center;
            ModeText(row, $"{count * price}", 598, 0, 73, 85, 17, true);
            void Change(bool add)
            {
                if (add) roster.Add(build);
                else roster.RemoveAt(roster.LastIndexOf(build));
                ShowBudget(name, preset, build, retry);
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

        ModeText(modes, "Выберите строку, чтобы увидеть смету. Люди в неё не входят.\nСтрелки меняют старт и оператора машины. Это может повлиять на исход.\nЧтобы изменить другие условия боя, нажмите «В подготовку».",
            24, 661, 674, 91, 15, tint: A.Muted);

        const int x = 722, w = 414;
        A.Place(modes, new ColorRect { Color = A.Pale }, x, 169, w, 516);
        ModeText(modes, $"Бюджет обороны   ·   {budget.Limit} кр.", x + 17, 179, 380, 33, 18, true);
        A.Place(modes, new ColorRect { Color = A.Rule }, x + 18, 217, 378, 9);
        A.Place(modes, new ColorRect { Color = quote.Affordable ? A.Teal : A.Rust },
            x + 18, 217, (int)Math.Min(378, quote.Total * 378 / budget.Limit), 9);
        ModeText(modes, "Потрачено", x + 17, 231, 170, 24, 15, tint: A.Muted);
        ModeText(modes, left < 0 ? "Не хватает" : "Остаётся", x + 219, 231, 177, 24, 15, tint: A.Muted);
        ModeText(modes, $"{quote.Total} кр.", x + 17, 251, 180, 40, 28).Name = "RosterTotal";
        ModeText(modes, $"{Math.Abs(left)} кр.", x + 218, 251, 178, 40, 28, tint: left < 0 ? A.Rust : A.Teal);
        ModeText(modes, $"Стартовые места   ·   {roster.Count} из 3", x + 17, 291, 380, 26, 16, true);
        if (plan == null)
            ModeText(modes, "Машины не выбраны", x + 17, 318, 380, 34, 15);
        else
        {
            double axis = plan.Goals.Single(g => g.Side == budget.Side).Center.Y;
            var slots = plan.Vehicles.Where(v => v.Side == budget.Side).ToArray();
            for (int i = 0; i < slots.Length; i++)
            {
                int index = i, top = 319 + i * 37;
                var slot = slots[i];
                var start = slot.Start.Position;
                string lane = start.Y < axis ? "севернее" : start.Y > axis ? "южнее" : "центр";
                string model = roster[i].Origin!.Name;
                string actor = plan.Actors.Single(a => a.Vehicle == slot.Vehicle).Actor;
                var line = ModeText(modes, $"{slot.Vehicle}   ·   {lane}   ·   {model}", x + 17, top, 291, 34, 15);
                line.Name = $"DefenseSlot{i}";
                line.MouseFilter = MouseFilterEnum.Pass;
                line.TooltipText = $"{actor}   /   Старт ({start.X}, {start.Y}) м";
                void Move(int to, string arrow, int left)
                {
                    var button = A.Place(modes, A.ActionButton(arrow, () =>
                    {
                        (roster[index], roster[to]) = (roster[to], roster[index]);
                        ShowBudget(name, preset, selected, retry);
                    }, A.Deep), left, top, 39, 34);
                    button.Name = $"MoveDefense{index}{(to < index ? "Up" : "Down")}";
                    button.Disabled = to < 0 || to >= slots.Length || roster[index] == roster[to];
                    if (!button.Disabled)
                        button.AccessibilityName = button.TooltipText = $"Переставить «{model}» на место «{slots[to].Vehicle}»";
                }
                Move(i - 1, "↑", x + 313);
                Move(i + 1, "↓", x + 358);
            }
        }

        var unit = Prices.Quote(selected);
        ModeText(modes, $"{selected.Origin!.Name}   ·   {unit.Total} кр. за шт.", x + 17, 431, 380, 29, 16, true);
        var lines = A.Place(modes, new RichTextLabel { Name = "UnitCosts", SelectionEnabled = true },
            x + 18, 463, 378, 120);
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
        ModeActions(name, ready ? plan : null, x, 698, w, retry?.Launched);
    }
}
