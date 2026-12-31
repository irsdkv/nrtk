using Godot;

namespace Nrtk;

public partial class Workshop
{
    private string? siteId;

    private void SitesForm()
    {
        var sites = scenario.Sites;
        var current = sites.FirstOrDefault(s => s.Id == siteId) ?? (siteId == "" ? null : sites.FirstOrDefault());
        Labeled("Участок", Navigate("FieldSite", [.. sites.Select(s => s.Id), "+ Новый участок"],
            current == null ? sites.Length : Array.IndexOf(sites, current),
            i => siteId = i == sites.Length ? "" : sites[i].Id));
        var name = current == null ? Entry("Название участка", "") : null;
        var kinds = Enum.GetValues<SiteKind>();
        var kind = SelectField("Тип участка", ["Заслон", "Завал", "Сетка", "Мина", "Ловушка", "Растяжка"],
            (int)(current?.Kind ?? SiteKind.Barrier));
        var point = Coordinates(current?.Body.Center);
        var radius = NumericEntry("Радиус, м", current?.Body.Radius.ToString() ?? "");
        var height = NumericEntry("Высота, м", current?.Body.Height.ToString() ?? "");
        var bottom = NumericEntry("Отметка основания, м", current?.Body.BaseZ?.ToString() ?? "");
        bottom.PlaceholderText = "На поверхности";
        bottom.AddThemeColorOverride("font_placeholder_color", Muted);
        var material = SelectField("Класс воздействия", MaterialNames, (int)(current?.Hazard?.Material ?? MaterialClass.Standard));
        var damage = NumericEntry("Урон, ед.", (current?.Hazard?.DamagePerEnergy ?? 0).ToString());
        var outage = NumericEntry("Отказ, с", Seconds(current?.Hazard?.OutageUs ?? 0), NumericVoiceKind.Seconds);
        bool Hazard() => kinds[kind.Selected] is SiteKind.Mine or SiteKind.Trap or SiteKind.Tripwire;
        void ShowImpact() => material.GetParent<Control>().Visible =
            damage.GetParent<Control>().Visible = outage.GetParent<Control>().Visible = Hazard();
        kind.ItemSelected += _ => ShowImpact();
        ShowImpact();
        Note("Заслон, завал и сетка мешают движению. Игровая опасность срабатывает при входе. Задайте положительный урон или время отказа до учёта защиты.");
        if (current != null) form.AddChild(Removal("Удалить участок", () =>
        {
            siteId = null;
            UpdatePlan(scenario with { Sites = sites.Where(s => s != current).ToArray() });
        }));
        readPlan = () =>
        {
            var body = new Obstacle(point() ?? throw new InvalidDataException("Укажите центр участка."),
                Parse<double>(radius.Text, "Радиус"), Parse<double>(height.Text, "Высота"),
                string.IsNullOrWhiteSpace(bottom.Text) ? null : Parse<double>(bottom.Text, "Отметка основания"));
            var impact = Hazard() ? new ImpactProfile(Parse<double>(damage.Text, "Урон"), Micros(outage, "Отказ"),
                Material: (MaterialClass)material.Selected) : null;
            if (impact is { DamagePerEnergy: 0, OutageUs: 0 })
                throw new InvalidDataException("Для опасного участка задайте урон или время отказа больше нуля.");
            var site = new FieldSite(current?.Id ?? name!.Text.Trim(), kinds[kind.Selected], body, impact);
            FieldSite[] next = current == null ? [.. sites, site] : sites.Select(s => s == current ? site : s).ToArray();
            _ = new FieldEffects(next, new Terrain(scenario.Map), scenario.DurationUs);
            siteId = site.Id;
            UpdatePlan(scenario with { Sites = next });
        };
    }
}
