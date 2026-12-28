using Godot;
using static Nrtk.AtlasUi;
using static Nrtk.EquipmentSource;

namespace Nrtk;

internal partial class EquipmentCatalog
{
    private void Pager(int number, int count, Action<int> change)
    {
        if (count == 1) return;
        var previous = Place(grid, ActionButton("Предыдущая", () => change(number - 1), White, Teal), 0, 544, 127, 38);
        previous.Disabled = number == 0;
        previous.Name = "PreviousPage";
        Line(grid, $"Страница {number + 1} из {count}", 132, 544, 268, 38, 15, Muted, true)
            .HorizontalAlignment = HorizontalAlignment.Center;
        var next = Place(grid, ActionButton("Далее  →", () => change(number + 1), White, Teal), 405, 544, 127, 38);
        next.Disabled = number == count - 1;
        next.Name = "NextPage";
    }

    private void Cards(Build selection)
    {
        Clear(grid);
        var cards = pages[page];
        string name = Category(cards[0].Domain);
        string caption = source == Field ? name : $"{Library(source)}  ·  {name}";
        Line(grid, caption, 0, 0, 414, 28, 16, Ink, true);
        Line(grid, $"Всего · {pages.Sum(p => p.Length)}", 415, 0, 117, 28, 15, Muted)
            .HorizontalAlignment = HorizontalAlignment.Right;
        int height = cards.Length > 4 ? 159 : 244;
        for (int i = 0; i < cards.Length; i++)
        {
            var family = cards[i];
            var selected = family.Variants.FirstOrDefault(b => ReferenceEquals(b, selection));
            var build = selected ?? family.Variants[0];
            bool multiple = family.Variants.Length > 1;
            var card = ActionButton("", () =>
            {
                if (multiple) Compare(family, build);
                else Cards(build);
            }, selected != null ? Teal : Rule, White);
            card.Name = $"Family{i}";
            Place(grid, card, i % 2 * 272, 36 + i / 2 * (height + 10), 260, height);
            int edge = selected != null ? 2 : 1;
            var inset = new ColorRect { Color = White, MouseFilter = MouseFilterEnum.Ignore };
            Place(card, inset, edge, edge, 260 - edge * 2, height - edge * 2);
            Place(inset, new ColorRect { Color = new("e4e8d9"), MouseFilter = MouseFilterEnum.Ignore },
                0, 0, 260 - edge * 2, height - 55 - edge);
            Place(card, MachinePortrait.Create(build), 3, 5, 254, height - 65);
            if (selected != null)
            {
                var mark = new ColorRect { Color = Teal, MouseFilter = MouseFilterEnum.Ignore };
                Place(card, mark, 227, 8, 24, 24);
                Line(mark, "✓", 0, 0, 24, 24, 16, White, true).HorizontalAlignment = HorizontalAlignment.Center;
            }
            string title = build.Id;
            string sub = source == Draft ? "Черновик" : $"Версия {build.Version}";
            if (source == Field)
            {
                var origin = build.Origin!;
                title = origin.Original;
                sub = $"{origin.Country} · {origin.Role}";
                if (multiple)
                {
                    var badge = new ColorRect { Color = Deep, MouseFilter = MouseFilterEnum.Ignore };
                    Place(card, badge, 8, 8, 108, 24);
                    Line(badge, $"Варианты · {family.Variants.Length}", 7, 0, 98, 24, 13, White, true);
                }
            }
            else sub += $" · {Purpose(build)}";
            Line(card, title, 11, height - 53, 238, 26, 17, Ink, true);
            Line(card, sub, 11, height - 29, 238, 23, 14, Muted);
            string price = "Цена не рассчитана";
            long? exact = null;
            if (source != Draft)
            {
                exact = Prices.Quote(build).Total;
                long minimum = exact.Value;
                foreach (var variant in family.Variants)
                    if (!ReferenceEquals(variant, build)) minimum = Math.Min(minimum, Prices.Quote(variant).Total);
                price = (multiple ? "от " : "") + $"{minimum} кр.";
            }
            int width = 14 + (int)Math.Ceiling(Bold.GetStringSize(price, fontSize: 13).X);
            var tag = Line(card, price, (selected != null ? 222 : 252) - width, 8, width, 24, 13, Teal, true);
            tag.HorizontalAlignment = HorizontalAlignment.Center;
            tag.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = White });
            card.TooltipText = $"{title}\n{sub}\n" + (source == Draft ? price : $"Со штатным запасом · {price}")
                + (multiple ? "\nСравнить варианты" : "");
            if (selected != null) Preview(family, build, false, exact);
        }
        Pager(page, pages.Length, next => { page = next; Cards(pages[next][0].Variants[0]); });
    }

    private void Compare(EquipmentFamily family, Build selection)
    {
        Clear(grid);
        var variants = family.Variants;
        int number = Array.FindIndex(variants, b => ReferenceEquals(b, selection)) / PageSize;
        Place(grid, ActionButton("←  К образцам", () => Cards(selection), Paper, Teal), 0, 0, 136, 32)
            .Name = "BackToFamilies";
        Line(grid, $"Варианты · {selection.Origin!.Original}", 148, 0, 382, 32, 17, Ink, true);
        Line(grid, "Оснащение и роль", 12, 38, 212, 24, 13, Muted, true);
        Line(grid, "Без груза", 257, 38, 80, 24, 13, Muted, true);
        Line(grid, "Скорость", 345, 38, 88, 24, 13, Muted, true);
        Line(grid, "Ресурс", 447, 38, 83, 24, 13, Muted, true);
        int row = 0;
        long? selectedPrice = null;
        foreach (var variant in variants.Skip(number * PageSize).Take(PageSize))
        {
            var origin = variant.Origin!;
            var preset = FieldCatalog.Find(origin.BuildId, origin.Version)!;
            bool active = ReferenceEquals(variant, selection);
            long price = Prices.Quote(variant).Total;
            if (active) selectedPrice = price;
            var color = active ? White : Ink;
            var button = ActionButton("", () => Compare(family, variant), active ? Deep : White, color);
            button.Name = $"Variant{row}";
            button.TooltipText = $"{origin.Caption}\n{origin.Role} · {variant.Id} · в. {variant.Version}";
            Place(grid, button, 0, 68 + row++ * 77, 532, 71);
            Line(button, (active ? "✓  " : "") + (origin.Variant ?? origin.Name), 12, 6, 236, 26, 16, color, true);
            Line(button, origin.Role, 12, 33, 236, 25, 14, active ? White : Muted);
            Line(button, $"{preset.MassKg:0.##} кг", 257, 6, 87, 26, 15, color);
            Line(button, preset.SpeedMps > 0 ? $"{preset.SpeedMps:g} м/с" : "—", 345, 6, 96, 26, 15, color);
            Line(button, $"{preset.Minutes} мин", 447, 6, 82, 26, 15, color);
            Line(button, $"Со штатным запасом · {price} кр.", 257, 33, 266, 25, 14, active ? White : Teal, true);
        }
        Pager(number, (variants.Length + PageSize - 1) / PageSize, n => Compare(family, variants[n * PageSize]));
        Preview(family, selection, true, selectedPrice);
    }
}
