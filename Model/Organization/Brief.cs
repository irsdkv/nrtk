using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Nrtk;

public enum ActorRole { Operator, Commander, Leader, Observer, Onboard, Supply }
public enum TaskState { Active, Cancelled, Completed }
public enum TextAuthor { Scenario, Player, Researcher }

public sealed record InitialTask(string Id, string Text, Point? Destination = null, string? Author = null);
public sealed record PlayerDirective(string Text, string? TaskId = null);

public sealed partial record ActorProfile
{
    public ActorRole Role { get; init; }
    public bool Human { get; init; }
    public string Division { get; init; } = "";
    public string? Superior { get; init; }
    public string InitialInfo { get; init; } = "";
    public string Charter { get; init; } = "";
    public InitialTask[] InitialTasks { get; init; } = [];
    public PlayerDirective? Directive { get; init; }
}

public sealed record KnownTask(string Id, string Text, Point? Destination, string? Author,
    string? UpdatedBy, long Revision, long ChangedUs, TaskState State);
public sealed record CharterRevision(string Text, TextAuthor Author, long Revision, long ChangedUs);
public sealed record ActiveDirective(string Text, string? TaskId, TextAuthor Author, long ChangedUs);

public sealed partial record ActorBrief(ActorRole Role, bool Human, string Division, string? Superior,
    string InitialInfo, CharterRevision Charter, ActiveDirective? Directive, long DirectiveRevision,
    ImmutableArray<KnownTask> Tasks)
{
    public bool Equals(ActorBrief? other) => ReferenceEquals(this, other) ||
        other != null && Role == other.Role && Human == other.Human && Division == other.Division &&
        Superior == other.Superior && CommandRevision == other.CommandRevision && CommandActive == other.CommandActive &&
        InitialInfo == other.InitialInfo && Charter == other.Charter &&
        Directive == other.Directive && DirectiveRevision == other.DirectiveRevision && Tasks.SequenceEqual(other.Tasks);

    public override int GetHashCode() => HashCode.Combine(Role, Division, Charter, DirectiveRevision);

    internal bool Active(string id) => Tasks.Any(t => t.Id == id && t.State == TaskState.Active);
}

public sealed partial record ActorView
{
    [JsonRequired] public ActorBrief Brief { get; init; } = Organization.Empty;
}

public static class Organization
{
    internal static readonly ActorBrief Empty = new(ActorRole.Operator, false, "", null, "",
        new("", TextAuthor.Scenario, 1, 0), null, 0, []);

    public static string RoleName(ActorRole role) => role switch
    {
        ActorRole.Operator => "Оператор",
        ActorRole.Commander => "Командир стороны",
        ActorRole.Leader => "Командир подразделения",
        ActorRole.Observer => "Наблюдатель",
        ActorRole.Onboard => "Бортовой актор",
        ActorRole.Supply => "Снабженец",
        _ => throw new ArgumentException("Неизвестная роль актора.")
    };

    internal static ActorBrief Initial(ActorProfile actor) => new(actor.Role, actor.Human, actor.Division,
        actor.Superior, actor.InitialInfo, new(actor.Charter, TextAuthor.Scenario, 1, 0),
        actor.Directive is { } d ? new(d.Text, d.TaskId, TextAuthor.Scenario, 0) : null,
        actor.Directive == null ? 0 : 1,
        [.. actor.InitialTasks.Select(t => new KnownTask(t.Id, t.Text, t.Destination, t.Author,
            t.Author, 1, 0, TaskState.Active))]);

    internal static bool ValidTask(string id, string text, Point? destination) =>
        !string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(text) &&
        (destination is not { } point || double.IsFinite(point.X) && double.IsFinite(point.Y));

    public static void Validate(Scenario scenario)
    {
        var people = scenario.Actors.ToDictionary(a => a.Actor);
        foreach (var actor in scenario.Actors)
        {
            bool SameSide(string name) => people.TryGetValue(name, out var other) && actor.Side == other.Side;
            if (!Enum.IsDefined(actor.Role))
                throw new InvalidDataException($"Проверьте роль актора «{actor.Actor}».");
            var seen = new HashSet<string> { actor.Actor };
            for (string? id = actor.Superior; id != null; id = people[id].Superior)
                if (!SameSide(id) || !seen.Add(id))
                    throw new InvalidDataException($"Проверьте сторону и цепочку подчинения актора «{actor.Actor}».");

            var ids = new HashSet<string>();
            foreach (var task in actor.InitialTasks)
                if (task == null || !ValidTask(task.Id, task.Text, task.Destination) ||
                    !ids.Add(task.Id) || task.Author != null && !SameSide(task.Author))
                    throw new InvalidDataException($"Проверьте номера, авторов и содержание задач актора «{actor.Actor}».");
            if (actor.Directive is { } d && (string.IsNullOrWhiteSpace(d.Text) ||
                d.TaskId != null && !ids.Contains(d.TaskId)))
                throw new InvalidDataException($"Проверьте текст и привязку указания для «{actor.Actor}».");
        }
    }
}
