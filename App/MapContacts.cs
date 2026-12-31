using Godot;

namespace Nrtk;

public partial class Battle
{
    // Only marks actually painted for this actor/frame participate in hover.
    private readonly List<(Contact Area,string Type,Vector2 At)> mapContactMarks = [];

    private string MapContactHint(Vector2 pointer)
    {
        if (view == null || !ReferenceEquals(pickEpisode,episode) || pickActor != view.Actor) return "";
        var nearby = mapContactMarks.Where(m => m.At.DistanceTo(pointer) <= 13)
            .OrderBy(m => m.At.DistanceSquaredTo(pointer)).ThenByDescending(m => m.Area.SampleUs).ToArray();
        if (nearby.Length == 0) return "";
        var (area,type,_) = nearby[0];
        var lines = new List<string>
        {
            ContactHintLine((Stale(area.SampleUs) ? "Архив · " : "") + type),
            ContactHintLine($"Замер {MapTimestamp(area.SampleUs)} · {Age(area.SampleUs)} назад"),
            ContactHintLine($"{PositionText(area.Estimate)}{HeightText(area.AltitudeM)} · ±{Measure(area.ErrorM)} м"),
            ContactHintLine("Источник · " + area.Source.ReplaceLineEndings(" "))
        };
        if (nearby.Length > 1)
            lines.Add(ContactHintLine($"Рядом ещё оценок: {nearby.Length - 1}"));
        return string.Join("\n",lines);
    }

    private static string ContactHintLine(string text)
    {
        // Bound the native popup in pixels, including long external source/type
        // names, without combining or altering the retained measurements.
        const float width = 280;
        if (AtlasUi.Body.GetStringSize(text,fontSize:16).X <= width) return text;
        string clipped = "";
        foreach (var rune in text.EnumerateRunes())
        {
            string next = clipped + rune;
            if (AtlasUi.Body.GetStringSize(next + "…",fontSize:16).X > width) break;
            clipped = next;
        }
        return clipped + "…";
    }
}
