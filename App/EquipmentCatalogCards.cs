using Godot;
using static Nrtk.AtlasUi;
using static Nrtk.EquipmentSource;

namespace Nrtk;

internal partial class EquipmentCatalog
{
    private void FinishPage(int number, int count, Action<int> change, Button? selected, (string Name, bool Hidden)? focus)
    {
        if (count > 1)
        {
            var previous = Place(grid, ActionButton("Предыдущая", () => change(number - 1), AtlasAction.Link), 0, 484, 127, 38);
            previous.Disabled = number == 0;
            if (previous.Disabled) previous.FocusMode = FocusModeEnum.None;
            previous.Name = "PreviousPage";
            Line(grid, $"Страница {number + 1} из {count}", 132, 484, 252, 38, 15, Muted, true)
                .HorizontalAlignment = HorizontalAlignment.Center;
            var next = Place(grid, ActionButton("Далее  →", () => change(number + 1), AtlasAction.Link), 389, 484, 127, 38);
            next.Disabled = number == count - 1;
            if (next.Disabled) next.FocusMode = FocusModeEnum.None;
            next.Name = "NextPage";
            if (focus?.Name == "PreviousPage") selected = previous.Disabled ? next : previous;
            if (focus?.Name == "NextPage") selected = next.Disabled ? previous : next;
        }
        if (focus is { } prior) selected?.GrabFocus(prior.Hidden);
    }

    private void Cards(Build selection, int offset = 0)
    {
        var focus = FocusIn(grid, details);
        Button? current = null;
        Clear(grid);
        var cards = pages[page];
        string name = Category(cards[0].Domain);
        string caption = source == Field ? name : $"{Library(source)}  ·  {name}";
        Line(grid, caption, 0, 0, 344, 31, 16, Ink, true);
        int first = pages.Take(page).Sum(p => p.Length) + 1;
        string unit = source == Field ? "Образцы" : "Сборки";
        Line(grid, $"{unit} {first}–{first + cards.Length - 1} из {pages.Sum(p => p.Length)}", 345, 0, 171, 31, 14, Muted)
            .HorizontalAlignment = HorizontalAlignment.Right;
        int height = cards.Length > 4 ? 140 : 215;
        for (int i = 0; i < cards.Length; i++)
        {
            var family = cards[i];
            var selected = family.Variants.FirstOrDefault(b => ReferenceEquals(b, selection));
            var build = selected ?? family.Variants[0];
            bool multiple = family.Variants.Length > 1;
            var card = ActionButton("", () =>
            {
                if (multiple)
                {
                    if (selected == null) explicitChoice = null;
                    Compare(family, build);
                }
                else
                {
                    explicitChoice = build;
                    Cards(build);
                }
            }, selected != null ? AtlasAction.Selected : AtlasAction.Secondary);
            card.Name = $"Family{i}";
            Place(grid, card, i % 2 * 262, 36 + i / 2 * (height + 8), 254, height);
            string title = build.Id;
            string sub = source == Draft ? "Черновик" : $"Версия {build.Version}";
            if (source == Field)
            {
                var origin = build.Origin!;
                title = origin.Original;
                string role = multiple ? $"Варианты · {family.Variants.Length}" : origin.Role;
                sub = $"{origin.Country} · {role}";
            }
            else sub += $" · {Purpose(build)}";
            bool longSub = Body.GetStringSize(sub, fontSize: 14).X > 234;
            int size = Bold.GetStringSize(title, fontSize: 16).X > 234 ? 14 : 16;
            int titleHeight = Bold.GetStringSize(title, fontSize: size).X > 234 ? 40 : 22;
            int subHeight = longSub ? 40 : 22;
            int top = height - titleHeight - subHeight - 5;
            Line(card, title, 10, top, 234, titleHeight, size, Ink, true).AutowrapMode = TextServer.AutowrapMode.WordSmart;
            var subtitle = Line(card, sub, 10, top + titleHeight, 234, subHeight, 14, Muted);
            subtitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            string price = "Цена не рассчитана";
            long? exact = source == Draft ? DraftPrice(build) : Prices.Quote(build).Total;
            if (exact is long minimum)
            {
                foreach (var variant in family.Variants)
                    if (!ReferenceEquals(variant, build)) minimum = Math.Min(minimum, Prices.Quote(variant).Total);
                price = (multiple ? "от " : "") + $"{minimum} кр.";
            }
            int width = (int)Math.Ceiling(Bold.GetStringSize(price, fontSize: 14).X) + 2;
            Line(card, price, 244 - width, 6, width, 22, 14, Teal, true)
                .HorizontalAlignment = HorizontalAlignment.Right;
            // Give the silhouette its own space, even beside a long player price.
            Place(card, MachinePortrait.Create(build), 32, 6, 207 - width, top - 8);
            if (selected != null) Line(card, "✓", 10, 6, 18, 22, 16, Teal, true);
            card.AccessibilityName = $"{title} · {sub} · {price}" + (multiple ? " · Сравнить варианты" : "");
            if (selected != null)
            {
                current = card;
                Preview(family, build, false, exact, offset);
            }
        }
        int home = Array.FindIndex(pages, p => p.Any(f => f.Variants.Any(b => ReferenceEquals(b, selection))));
        void Show(int next) { page = next; Cards(selection); }
        if (page != home) Away(selection, home, () => Show(home));
        FinishPage(page, pages.Length, Show, current, focus);
    }

    private static long? DraftPrice(Build build)
    {
        try
        {
            build.Validate();
            return Prices.Quote(build).Total;
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or ArithmeticException)
        {
            return null;
        }
    }

    private void Away(Build selected, int number, Action back)
    {
        ClearPreview();
        Line(details, "ВЫБРАНО НА ДРУГОЙ СТРАНИЦЕ", 20, 18, 324, 24, 13, Muted, true);
        Place(details, MachinePortrait.Create(selected), 20, 55, 324, 160);
        string version = source == Draft ? "Черновик" : $"в. {selected.Version}";
        string name = source == Field ? $"{selected.Origin!.Original} · {selected.Origin.Variant ?? selected.Origin.Name}\n" : "";
        var caption = Text($"{name}{selected.Id} · {version}", 17, Ink, true);
        caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        caption.ClipText = true;
        caption.TooltipText = caption.Text;
        caption.MouseFilter = MouseFilterEnum.Pass;
        Place(details, caption, 20, 221, 324, 124);
        Line(details, "Вернитесь к выбору или нажмите на другую карточку.",
            20, 365, 324, 75, 16, Muted).AutowrapMode = TextServer.AutowrapMode.WordSmart;
        string shortName = source == Field ? selected.Origin!.Variant ?? selected.Origin.Original : selected.Id;
        string label = $"К «{shortName}» · стр. {number + 1}";
        if (Bold.GetStringSize(label, fontSize: 15).X > 280) label = $"К выбору на странице {number + 1}";
        Place(details, ActionButton(label, back, AtlasAction.Primary), 20, 459, 324, 42).Name = "ReturnToSelection";
    }

    private void Compare(EquipmentFamily family, Build selection, int? pageNumber = null, int offset = 0,
        Action<Build>? returnToMatches = null)
    {
        var focus = FocusIn(grid, details);
        Button? current = null;
        Clear(grid);
        var variants = family.Variants;
        int home = Array.FindIndex(variants, b => ReferenceEquals(b, selection)) / PageSize;
        int number = pageNumber ?? home;
        int Scroll() => details.GetNodeOrNull<ScrollContainer>("Narrative")?.ScrollVertical ?? offset;
        void Show(int next) => Compare(family, selection, next, Scroll(), returnToMatches);

        string back = returnToMatches == null ? "←  К образцам" : "←  К найденным";
        void Return()
        {
            if (returnToMatches != null) returnToMatches(selection);
            else Cards(selection);
        }
        Place(grid, ActionButton(back, Return, AtlasAction.Link), 0, 0, 136, 32)
            .Name = "BackToFamilies";
        string original = selection.Origin!.Original;
        string caption = $"{original}   /   Варианты";
        if (Bold.GetStringSize(caption, fontSize: 17).X > 366) caption = original;
        if (returnToMatches != null) caption = "Серия без текстового фильтра";
        Line(grid, caption, 148, 0, 366, 32, 17, Ink, true).HorizontalAlignment = HorizontalAlignment.Right;
        bool device = family.Domain == FieldDomain.Device;
        Line(grid, "Вариант и роль", 10, 30, 192, 38, 14, Muted, true);
        void Column(string text, int x, int width) =>
            Line(grid, text, x, 30, width, 38, 13, Muted, true).HorizontalAlignment = HorizontalAlignment.Center;
        Column(device ? "Масса, кг" : "Масса, кг\nс грузом", 204, 76);
        Column(device ? "Обзор, м" : "Груз, кг\nсвободно из", 281, 107);
        Column(device ? "Подавление, м" : "Скорость, м/с\nштатно → 100%", 389, 122);

        int row = 0;
        foreach (var variant in variants.Skip(number * PageSize).Take(PageSize))
        {
            var origin = variant.Origin!;
            var stats = new Specs(variant);
            bool active = ReferenceEquals(variant, selection);
            long price = Prices.Quote(variant).Total;
            var color = active ? Deep : Ink;
            var button = ActionButton("", () =>
            {
                explicitChoice = variant;
                Compare(family, variant, number, Scroll(), returnToMatches);
            }, active ? AtlasAction.Selected : AtlasAction.Choice);
            button.Name = $"Variant{row}";
            button.AccessibilityName = $"{origin.Caption} · {origin.Role} · {variant.Id} · в. {variant.Version} · {price} кр.";
            Place(grid, button, 0, 70 + row++ * 69, 516, 65);
            string name = (active ? "✓  " : "") + (origin.Variant ?? origin.Name);
            bool longer = Bold.GetStringSize(name, fontSize: 16).X > 192;
            var label = Line(button, name, 10, 2, 192, longer ? 39 : 22, longer ? 14 : 16, color, true);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            var role = Line(button, origin.Role, 10, longer ? 41 : 24, 192, longer ? 22 : 39, 14, active ? Deep : Muted);
            role.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            void Value(string text, int x, int width) =>
                Line(button, text, x, 2, width, 20, 15, color, true).HorizontalAlignment = HorizontalAlignment.Center;
            Value(stats.Mass, 204, 76);
            string? range = stats.Observation;
            string middle = stats.Preset.CapacityKg == 0 ? "—" : stats.Free;
            if (device) middle = range == null ? "—" : $"до {range}";
            Value(middle, 281, 107);
            Value((device ? stats.Suppression : stats.Speed) ?? "—", 389, 122);
            string channels = string.Join(", ", stats.Preset.Channels.Select(Channel));
            string observation = range == null ? "Без каналов наблюдения" :
                device ? $"Каналы · {channels}" : $"Обзор до {range} м · {channels}";
            Line(button, observation, 206, 22, 298, 20, 14, color).HorizontalAlignment = HorizontalAlignment.Right;
            string extra = stats.Trailer is { } kg ? $"Прицеп {kg} кг · " : "";
            Line(button, $"{extra}{stats.Preset.Minutes} мин · {price} кр.", 206, 42, 298, 21, 15, Teal, true)
                .HorizontalAlignment = HorizontalAlignment.Right;
            if (active)
            {
                current = button;
                Preview(family, selection, true, price, offset);
            }
        }
        if (number != home) Away(selection, home, () => Show(home));
        FinishPage(number, (variants.Length + PageSize - 1) / PageSize, Show, current, focus);
    }
}
