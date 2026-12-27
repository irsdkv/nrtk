using System.Globalization;

namespace Nrtk;

// Only the program interprets the three sources. Free text remains part of the actor's input.
internal sealed class ReferenceIntent
{
    public KnownTask? Task { get; }
    public Point Destination { get; private set; }
    public bool Wait { get; private set; }
    public bool UsePayload { get; private set; } = true;

    public ReferenceIntent(ActorBrief brief, Point destination)
    {
        Destination = destination;
        string? selected = brief.Directive?.TaskId;
        foreach (var task in brief.Tasks)
            if (task.State == TaskState.Active && (selected == null || selected == task.Id) &&
                (Task == null || task.ChangedUs >= Task.ChangedUs))
                Task = task;

        Read(brief.Charter.Text);
        if (Task != null)
        {
            Read(Task.Text);
            Destination = Task.Destination ?? Destination;
        }
        if (brief.Directive != null) Read(brief.Directive.Text);
    }

    private void Read(string text)
    {
        if (text.Length == 0) return;
        foreach (string phrase in text.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (phrase.ToLowerInvariant())
            {
                case "жди": Wait = true; break;
                case "действуй": Wait = false; break;
                case "жди задачи": Wait = Task == null; break;
                case "без воздействия": UsePayload = false; break;
                case "воздействуй": UsePayload = true; break;
                default:
                    if (phrase.StartsWith("К точке ", StringComparison.OrdinalIgnoreCase) &&
                        phrase[8..].Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var x, var y] &&
                        Number(x, out double a) && Number(y, out double b))
                        Destination = new(a, b);
                    break;
            }
        }
    }

    private static bool Number(string value, out double number) =>
        double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
        double.IsFinite(number);
}
