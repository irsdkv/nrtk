using System.Collections.Immutable;

namespace Nrtk;

// A scope names a section of one side's service. Mark IDs are local to a section.
public sealed record BoardProfile(string Side, string Address, BoardGrant[] Grants, BoardSubscription[] Subscriptions);
public sealed record BoardGrant(string Actor, string Scope, bool Read, bool Publish, bool Edit);
public sealed record BoardSubscription(string Actor, string Scope, long IntervalUs);

public sealed partial record Scenario
{
    public BoardProfile[] Boards { get; init; } = [];
}

// A free-form report is the author's claim. It carries no reference to an object in the world.
public sealed record BoardEdit(string Scope, string Id, long ExpectedVersion, Point Position,
    string Text, long ObservedUs, double ErrorM, bool Delete = false);
public sealed record BoardRevision(string Scope, string Id, long Version, string Author, Point Position,
    string Text, long ObservedUs, double ErrorM, bool Deleted, long CreatedUs);
public sealed record ReceivedMark(BoardRevision Mark, long ReceivedUs);
public sealed record BoardReply(long OperationId, string Scope, string Id, long AppliedVersion, string? Error, bool Publish);
public sealed record BoardVersion(string Id, long Version);
public sealed record BoardRead(string Scope, ImmutableArray<BoardVersion> Known)
{
    public bool Equals(BoardRead? other) =>
        other != null && Scope == other.Scope && Known.SequenceEqual(other.Known);
    public override int GetHashCode() => Scope.GetHashCode();
}

public sealed partial record MessageContent
{
    public BoardEdit? Edit { get; init; }
    public BoardRead? Read { get; init; }
    public BoardRevision? Revision { get; init; }
    public BoardReply? Reply { get; init; }
}

public sealed partial record DeliveryResult
{
    public BoardReply? Reply { get; init; }
}

public sealed partial record ActorView
{
    public ImmutableArray<ReceivedMark> Marks { get; init; } = [];
    public ImmutableArray<BoardReply> BoardReplies { get; init; } = [];

    private bool BoardEquals(ActorView other) =>
        Marks.SequenceEqual(other.Marks) && BoardReplies.SequenceEqual(other.BoardReplies);
}
