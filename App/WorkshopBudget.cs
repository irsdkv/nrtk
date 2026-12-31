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

    internal void ChangeDefense(Scenario original, Action results, Action<Episode> launched)
    {
        string name = PlanKinds.Single(p => p.Kind == BattleKind.Endurance).Name;
        if (ReferenceEquals(original, quickDefense) && quickEndurance != null)
        {
            if (!ReferenceEquals(original, retryEnduranceSource))
            {
                retryEnduranceSource = original;
                retryEndurance = quickEndurance;
            }
            ShowEnduranceRoster(name, retryEndurance!, retry: (() => { Go(AtlasPage.Session); results(); }, launched));
            return;
        }
        ShowBudget(name, original, retry: (() => { Go(AtlasPage.Session); results(); }, launched));
    }

    private void ShowBudget(string name, Scenario preset, Build? selected = null,
        (Action Back, Action<Episode> Launched)? retry = null, string? focus = null)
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

        bool hideFocus = GetViewport().GuiGetFocusOwner()?.HasFocus(true) == false;
        string detail = retry == null ? "оборона на истощение" : "Состав для следующего боя сохраняется при возврате к итогам";
        ModePage("Состав и бюджет", $"{TeamPresentation.Name(budget.Side)}   ·   {detail}    /    1–3 машины    /    до {budget.Limit} игровых кредитов на бой",
            retry?.Back ?? (() => ShowMission(name, preset)), retry == null ? "К задаче" : "К итогам");

        string Preview(long total) => $"{quote.Total} → {total} кр. " + (total > budget.Limit
            ? $"Не хватит {total - budget.Limit} кр." : $"Останется {budget.Limit - total} кр.");

        ModeText(modes, "Готовые сборки", 34, 152, 340, 35, 15, true, A.Muted);
        ModeText(modes, "Цена", 405, 152, 65, 35, 15, true, A.Muted);
        ModeText(modes, "Количество", 482, 152, 110, 35, 15, true, A.Muted);
        ModeText(modes, "Сумма", 610, 152, 70, 35, 15, true, A.Muted);
        int y = 187;
        foreach (var build in options)
        {
            int count = roster.Count(b => b == build);
            long price = Prices.Quote(build).Total;
            string model = build.Origin!.Name;
            bool current = build == selected;
            var row = A.Place(modes, A.ActionButton("", () => ShowBudget(name, preset, build, retry),
                current ? AtlasAction.Selected : AtlasAction.Secondary), 24, y, 656, 87);
            row.Name = "Option" + build.Origin.SourceId;
            row.AccessibilityName = row.TooltipText = $"{Caption(build)} · из чего складывается цена";
            A.Place(row, MachinePortrait.Create(build), 8, 7, 86, 73);
            ModeText(row, model, 104, 6, 270, 26, 17, true, current ? A.Deep : A.Ink);
            string role = build.PayloadOptions() switch
            {
                [] => "Разведка · без орудия",
                [{ Effect.Impact: { RadiusM: > 0, DamagePerEnergy: > 0 } } load] =>
                    $"Огонь по площади · зарядов {load.Charges}",
                var loads => $"Зарядов — {loads.Sum(p => p.Charges)}"
            };
            ModeText(row, role, 104, 32, 270, 23, 15);
            ModeText(row, $"до {EquipmentCatalog.SpeedLimits(build).Fitted:0.##} м/с · обзор до {build.Camera.RangeMeters} м",
                104, 55, 270, 23, 15, tint: A.Muted);
            ModeText(row, $"{price}", 381, 0, 60, 87);
            ModeText(row, $"{count}", 487, 0, 42, 87, 17, true).HorizontalAlignment = HorizontalAlignment.Center;
            ModeText(row, count == 0 ? "—" : $"{count * price}", 586, 0, 65, 87, 16, true);
            void Change(bool add)
            {
                if (add) roster.Add(build);
                else roster.RemoveAt(roster.LastIndexOf(build));
                ShowBudget(name, preset, build, retry, (add ? "Add" : "Remove") + build.Origin.SourceId);
            }
            var minus = A.Place(modes, A.ActionButton("−", () => Change(false), AtlasAction.Secondary), 471, y + 23, 40, 41);
            var plus = A.Place(modes, A.ActionButton("+", () => Change(true), AtlasAction.Secondary), 554, y + 23, 40, 41);
            minus.Name = "Remove" + build.Origin.SourceId;
            plus.Name = "Add" + build.Origin.SourceId;
            minus.Disabled = count == 0;
            plus.Disabled = roster.Count == 3;
            if (!minus.Disabled)
                minus.AccessibilityName = minus.TooltipText = $"Убрать «{model}» с места {roster.LastIndexOf(build) + 1}. {Preview(quote.Total - price)}";
            if (!plus.Disabled)
                plus.AccessibilityName = plus.TooltipText = $"Добавить «{model}» на место {roster.Count + 1}. {Preview(quote.Total + price)}";
            y += 92;
        }

        ModeText(modes, "Скорость с оснащением. Для сметы выберите строку. Люди в смету не входят.\n" +
            "«+» добавляет машину в конец, «−» убирает последнюю машину этой модели.",
            24, 642, 656, 46, 14, tint: A.Muted);
        A.Place(modes, new ColorRect { Color = A.Rule }, 24, 688, 1112, 1);
        ModeText(modes, "Нужна другая сборка или свои условия боя?", 24, 700, 656, 25, 16, true);
        ModeText(modes, "В подготовке выберите машину. В каталоге доступны «Мои версии» и конструктор.",
            24, 725, 656, 24, 15, tint: A.Muted);

        const int x = 721, w = 396;
        A.Place(modes, new ColorRect { Color = A.Pale }, 702, 152, 434, 521);
        ModeText(modes, $"Потрачено из {budget.Limit} кр.", x, 166, 215, 25, 15, true, A.Muted);
        ModeText(modes, left < 0 ? "Не хватает" : "Остаётся", 940, 166, 177, 25, 15, true, A.Muted)
            .HorizontalAlignment = HorizontalAlignment.Right;
        ModeText(modes, $"{quote.Total} кр.", x, 191, 210, 42, 28).Name = "RosterTotal";
        var balance = ModeText(modes, $"{Math.Abs(left)} кр.", 940, 191, 177, 42, 28, tint: left < 0 ? A.Rust : A.Teal);
        balance.Name = "RosterBalance";
        balance.HorizontalAlignment = HorizontalAlignment.Right;
        A.Place(modes, new ColorRect { Color = A.Rule }, x, 239, w, 8);
        A.Place(modes, new ColorRect { Color = quote.Affordable ? A.Teal : A.Rust },
            x, 239, (int)Math.Min(w, quote.Total * w / budget.Limit), 8);
        ModeText(modes, "Стартовые места", x, 255, 250, 26, 16, true);
        ModeText(modes, $"{roster.Count} из 3", 1017, 255, 100, 26, 15, tint: A.Muted)
            .HorizontalAlignment = HorizontalAlignment.Right;
        for (int i = 0; i < 3; i++)
        {
            int top = 285 + i * 46;
            A.Place(modes, new ColorRect { Color = A.Rule }, x, top + 39, w, 1);
            if (i >= roster.Count)
            {
                ModeText(modes, $"Место {i + 1}", x, top, 140, 34, 14, tint: A.Muted);
                ModeText(modes, "Свободно", 865, top, 174, 34, 14, tint: A.Muted);
            }
        }
        if (plan != null)
        {
            double axis = plan.Goals.Single(g => g.Side == budget.Side).Center.Y;
            var slots = plan.Vehicles.Where(v => v.Side == budget.Side).ToArray();
            for (int i = 0; i < slots.Length; i++)
            {
                int index = i, top = 285 + i * 46;
                var slot = slots[i];
                var start = slot.Start.Position;
                string lane = start.Y < axis ? "севернее" : start.Y > axis ? "южнее" : "центр";
                string model = roster[i].Origin!.Name;
                string actor = plan.Actors.Single(a => a.Vehicle == slot.Vehicle).Actor;
                var line = ModeText(modes, $"{slot.Vehicle} · {lane}", x, top, 140, 34, 14);
                ModeText(modes, model, 865, top, 174, 34, 14, true).Name = $"DefenseModel{i}";
                line.Name = $"DefenseSlot{i}";
                line.MouseFilter = MouseFilterEnum.Pass;
                line.TooltipText = $"{actor}   /   Старт ({start.X}, {start.Y}) м";
                void Move(int to, string arrow, int left)
                {
                    string direction = to < index ? "Up" : "Down";
                    var button = A.Place(modes, A.ActionButton(arrow, () =>
                    {
                        (roster[index], roster[to]) = (roster[to], roster[index]);
                        ShowBudget(name, preset, roster[to], retry, $"MoveDefense{to}{direction}");
                    }, AtlasAction.Secondary), left, top, 34, 34);
                    button.Name = $"MoveDefense{index}{direction}";
                    button.Disabled = to < 0 || to >= slots.Length || roster[index] == roster[to];
                    if (!button.Disabled)
                        button.AccessibilityName = button.TooltipText = $"Переставить «{model}» на место «{slots[to].Vehicle}»";
                }
                Move(i - 1, "↑", 1045);
                Move(i + 1, "↓", 1083);
            }
        }

        ModeText(modes, "Стрелки меняют старт и оператора машины.", x, 419, w, 26, 14, tint: A.Muted);
        var unit = Prices.Quote(selected);
        ModeText(modes, selected.Origin!.Name, x, 450, 217, 29, 16, true);
        ModeText(modes, $"{unit.Total} кр. за машину", 940, 450, 177, 29, 16, true)
            .HorizontalAlignment = HorizontalAlignment.Right;
        ShowUnitCosts(selected, unit);

        bool ready = plan != null && quote.Affordable;
        string hint = plan == null ? "Добавьте хотя бы одну машину кнопкой «+»."
            : left < 0 ? $"Сократите расходы хотя бы на {-left} кр. Уберите машину кнопкой «−» или замените её более дешёвой."
            : roster.Count == 3 ? "Состав готов. Для замены сначала уберите машину кнопкой «−»."
            : $"Состав готов. Если добавить «{selected.Origin.Name}»\n{Preview(quote.Total + unit.Total)}";
        A.Place(modes, new ColorRect { Color = ready ? A.Sage : A.Warm }, x, 598, w, 63);
        A.Place(modes, new ColorRect { Color = ready ? A.Teal : A.Rust }, x, 598, 3, 63);
        ModeText(modes, hint, x + 14, 598, w - 24, 63, 14, tint: ready ? A.Ink : A.Rust).Name = "BudgetHint";
        ModeActions(name, ready ? plan : null, 699, 701, 437, retry?.Launched);

        // Keep repeated Enter on the same action, or on the row when that action runs out.
        foreach (var button in modes.GetChildren().OfType<Button>())
            if (button.Disabled) button.FocusMode = FocusModeEnum.None;
        var neutral = modes.GetNode<Button>("Option" + selected.Origin.SourceId);
        var target = focus == null ? neutral : modes.GetNode<Button>(focus);
        FocusChoice(target.Disabled ? neutral : target, hideFocus);
    }

    private void ShowUnitCosts(Build model, PriceQuote unit)
    {
        var lines = A.Place(modes, new RichTextLabel
        {
            Name = "UnitCosts", SelectionEnabled = true, TabStops = [122, 44, 204],
            TooltipText = string.Join("\n", unit.Lines.Select(line => $"{line.Detail}   ·   {line.Amount} кр."))
        }, 721, 481, 396, 112);
        lines.AddThemeFontOverride("normal_font", A.Body);
        lines.AddThemeFontOverride("bold_font", A.Bold);
        lines.AddThemeFontSizeOverride("normal_font_size", 14);
        lines.AddThemeFontSizeOverride("bold_font_size", 14);
        lines.AddThemeColorOverride("default_color", A.Muted);
        lines.AddThemeConstantOverride("line_separation", 5);
        void Item(PriceLine line)
        {
            var part = model.Design.Parts.FirstOrDefault(p => Spare.OriginalSerial(model.Id, p.Id) == line.Serial);
            string label = part?.Profile.Kind switch
            {
                PartKind.Platform => "Платформа",
                PartKind.Payload => "Орудие",
                _ => line.Detail
            };
            lines.AddText(label + "\t");
            lines.PushBold();
            lines.PushColor(A.Ink);
            lines.AddText($"{line.Amount}");
            lines.Pop();
            lines.Pop();
        }
        int rows = (unit.Lines.Length + 1) / 2;
        for (int i = 0; i < rows; i++)
        {
            if (i > 0) lines.AddText("\n");
            Item(unit.Lines[i]);
            if (i + rows < unit.Lines.Length)
            {
                lines.AddText("\t");
                Item(unit.Lines[i + rows]);
            }
        }
    }
}
