namespace Nrtk;

public sealed partial class Knowledge
{
    private ActorBrief brief = Organization.Empty;

    private void RestoreBrief(ActorBrief saved, long nowUs)
    {
        if (saved.Role != brief.Role || saved.Human != brief.Human || saved.CommandRevision < 1 ||
            (!mutableCommandHierarchy || saved.CommandRevision == 1) &&
                (saved.Division != brief.Division || saved.Superior != brief.Superior || saved.CommandActive != brief.CommandActive) ||
            saved.InitialInfo != brief.InitialInfo ||
            saved.Charter.Revision < 1 || saved.Charter.ChangedUs < 0 || saved.Charter.ChangedUs > nowUs ||
            saved.DirectiveRevision < brief.DirectiveRevision || saved.Tasks.IsDefault ||
            saved.Tasks.Any(t => t == null || t.Revision < 1 || t.ChangedUs < 0 || t.ChangedUs > nowUs ||
                !Organization.ValidTask(t.Id, t.Text, t.Destination)) ||
            saved.Tasks.DistinctBy(t => t.Id).Count() != saved.Tasks.Length ||
            !saved.Tasks.Take(brief.Tasks.Length).Select(t => (t.Id, t.Author))
                .SequenceEqual(brief.Tasks.Select(t => (t.Id, t.Author))) ||
            saved.Directive is { } d && (saved.DirectiveRevision == 0 || string.IsNullOrWhiteSpace(d.Text) ||
                d.ChangedUs < 0 || d.ChangedUs > nowUs || d.TaskId != null && !saved.Active(d.TaskId)))
            throw new InvalidDataException($"Повреждены личные вводные актора «{actor}».");
        brief = saved;
    }

    internal long SetCharter(string text, TextAuthor author, long nowUs)
    {
        long revision = checked(brief.Charter.Revision + 1);
        brief = brief with { Charter = new(text, author, revision, nowUs) };
        return revision;
    }

    internal long SetDirective(PlayerDirective? directive, TextAuthor author, long nowUs)
    {
        if (directive != null && (string.IsNullOrWhiteSpace(directive.Text) ||
            directive.TaskId is { } id && !brief.Active(id)))
            throw new ArgumentException("Введите указание и выберите действующую задачу или оставьте без привязки.");
        brief = brief with
        {
            Directive = directive == null ? null : new(directive.Text, directive.TaskId, author, nowUs),
            DirectiveRevision = checked(brief.DirectiveRevision + 1)
        };
        return brief.DirectiveRevision;
    }
}

public sealed partial class Episode
{
    // An intervention can arrive mid-decision, including on pause. Existing inputs keep their revisions.
    private TextAuthor Editor(string actor)
    {
        var profile = Actor(actor);
        if (Finished || TechnicallyStopped || PlayerSide != null && PlayerSide != profile.Side || !profile.Program.AcceptsText)
            throw new InvalidOperationException("Изменение инструкций этого актора недоступно.");
        return PlayerSide == null ? TextAuthor.Researcher : TextAuthor.Player;
    }

    public void SetCharter(string actor, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var author = Editor(actor);
        long revision = KnowledgeOf(actor).SetCharter(text, author, NowUs);
        LogEdit(actor, author, $"Устав №{revision} · {text}");
    }

    public void SetDirective(string actor, PlayerDirective? directive)
    {
        var author = Editor(actor);
        long revision = KnowledgeOf(actor).SetDirective(directive, author, NowUs);
        string binding = directive?.TaskId is { } id ? $"Задача «{id}»" : "Без привязки";
        LogEdit(actor, author, directive == null ? $"Указание №{revision} снято" :
            $"Указание №{revision} · {binding} · {directive.Text}");
    }

    private void LogEdit(string actor, TextAuthor author, string detail) =>
        journal.Add(NowUs, "intervention", actor,
            (author == TextAuthor.Player ? "Игрок" : "Исследователь") + " · " + detail, audience: actor);
}
