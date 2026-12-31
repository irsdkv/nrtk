using System.Globalization;
using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private Control InitialDirectiveMap(ActorProfile actor, Scenario plan, TextEdit field, Action<string> changeDraft,
        Func<bool> current)
    {
        var panel = new VBoxContainer { Name = "InitialDirectiveMapPanel", CustomMinimumSize = new(380, 0) };
        panel.AddThemeConstantOverride("separation", 8);
        Label Caption(string text, bool strong = false)
        {
            var label = A.Text(text, 14, A.Ink, strong);
            label.CustomMinimumSize = new(380, 0);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            panel.AddChild(label);
            return label;
        }
        Caption($"План для машины «{actor.Vehicle}»", true);
        var terrain = new Terrain(plan.Map);
        var vehicle = plan.Vehicles.Single(v => v.Vehicle == actor.Vehicle);
        var map = PositionsMap(terrain, vehicle, 380, selectVehicle: false);
        map.Name = "InitialDirectiveMap";
        map.MouseFilter = MouseFilterEnum.Stop;
        map.MouseDefaultCursorShape = CursorShape.Cross;
        map.ProposalLabel = "Точка в указании";
        map.TooltipText = "Выберите точку. Она попадёт в текст указания до «Применить».";
        panel.AddChild(map);
        var location = Caption("");
        location.Name = "InitialDirectivePoint";
        location.CustomMinimumSize = new(380, 40);
        Caption("Линия показывает направление на точку. Препятствия машина не обходит сама.");
        void Preview()
        {
            var target = InitialDirectivePoint(field.Text, actor.Vehicle, terrain);
            map.Proposal = target;
            location.Text = target is { } p ? "Точка в указании · " + PositionMap.Location(p)
                : "Укажите на карте, куда отправить разведчика. Точку можно изменить до старта.";
            map.QueueRedraw();
        }
        field.TextChanged += Preview;
        field.TextSet += Preview;
        string? beforePick = null, afterPick = null;
        map.GuiInput += e =>
        {
            if (!current() || e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
            var point = map.ClickPoint(click.Position);
            string prefix = field.Text == afterPick ? beforePick! : field.Text;
            string route = FormattableString.Invariant($"Машина {actor.Vehicle}\nК точке {point.X:0.######} {point.Y:0.######}");
            beforePick = prefix;
            afterPick = prefix + (prefix.Length == 0 || prefix.EndsWith('\n') ? "" : "\n") + route;
            changeDraft(afterPick);
            map.AcceptEvent();
        };
        map.Draw += () =>
        {
            if (map.Proposal is not { } point) return;
            var at = MapPixel(terrain, map.Size, point);
            var start = MapPixel(terrain, map.Size, vehicle.Start.Position);
            map.DrawDashedLine(start, at, A.Ink, 2, 6, true);
            map.DrawCircle(at, 7, A.White);
            map.DrawCircle(at, 5, A.Gold);
            map.DrawCircle(at, 7, A.Ink, false, 1, true);
        };
        Preview();
        return panel;
    }

    // Read recognized route coordinates for the illustration without rewriting the saved text.
    private static Point? InitialDirectivePoint(string text, string primary, Terrain terrain)
    {
        Point? target = null;
        string scope = primary;
        foreach (var phrase in ReferenceProgram.Preview(text))
        {
            if (phrase.Syntax != ReferenceSyntax.Command) return null;
            if (phrase.Phrase.StartsWith("Машина ", StringComparison.OrdinalIgnoreCase))
            {
                scope = phrase.Phrase[7..].Trim();
                target = null;
            }
            else if (scope == primary)
            {
                string? coordinates = phrase.Phrase.StartsWith("К точке ", StringComparison.OrdinalIgnoreCase) ? phrase.Phrase[8..] :
                    phrase.Phrase.StartsWith("Задним ходом к точке ", StringComparison.OrdinalIgnoreCase) ? phrase.Phrase[20..] : null;
                if (coordinates?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var x, var y])
                {
                    var p = new Point(double.Parse(x.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture),
                        double.Parse(y.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture));
                    target = terrain.Contains(p) ? p : null;
                }
                else if (phrase.Phrase.ToLowerInvariant() is "к отметке" or "остановись" or "выключи привод") target = null;
            }
        }
        return scope == primary ? target : null;
    }
}
