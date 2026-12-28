using System.Collections.Immutable;

namespace Nrtk;

public sealed partial record Request { public MechanicalCommand? Mechanical { get; init; } }
public sealed partial record Command { public MechanicalCommand? Mechanical { get; init; } }

public sealed record MechanismStatus(string Part, string Name, JointProfile? Joint, double Offset,
    bool Releasable, bool CanPlace, bool Cargo, MechanicalAction? Active, bool Waiting);

public sealed partial record Telemetry
{
    public ImmutableArray<MechanismStatus> Mechanisms { get; init; } = [];
}

internal sealed partial class BattleUnit
{
    internal string? ReleaseProblem(string partId)
    {
        if (Build.RemoteNodes == null && Riders.Length == 0 || !Design.Parts.Any(p => p.Id == partId)) return null;
        foreach (var part in Mechanics.Subtree(partId))
        {
            if (Build.RemoteNodes?.Parts.Contains(part.Id) == true)
                return "Размещением выносного узла управляет контроллер.";
            if (Riders.Any(c => c.Launch.Mount?.Cradle == part.Id))
                return "Сначала отделите аппарат от носителя.";
        }
        return null;
    }

    // The controller reports mounted hardware. A detached load's descent and
    // the true height of a support are not actuator readings.
    internal IEnumerable<MechanismStatus> Mechanisms()
    {
        var active = Mechanics.RequiresStop ? Mechanics.Capture().Active : null;
        bool waiting = active != null && !Mechanics.Requests.Keys.Any(Allocate().HasPower);
        foreach (var part in Design.Parts)
        {
            if (part.Parent == null || Build.RemoteNodes?.Parts.Contains(part.Id) == true) continue;
            var joint = Design.Installed(part.Id) ? part.Profile.Joint : null;
            bool releasable = !Design.Included.Contains(part.Id) && Design.PortOf(part.Parent, part.Mount!).Releasable &&
                (Design.OnBoard(part.Id) || Design.Towed(part.Id)) && ReleaseProblem(part.Id) == null && !CarriesDrop(part.Id);
            if (joint == null && !releasable) continue;
            bool place = releasable && Design.Get(part.Parent).Profile.Joint?.Axis == JointAxis.Winch && Design.OnBoard(part.Id);
            bool operating = active?.PartId == part.Id;
            yield return new(part.Id, part.Profile.Name, joint, part.Offset, releasable, place, part.Cargo,
                operating ? active!.Action : null, operating && waiting);
        }
    }
}
