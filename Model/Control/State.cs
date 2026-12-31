namespace Nrtk;

internal sealed partial class Controls
{
    internal sealed record State(Permission[] Permissions, Preparation[] Preparations, Knowledge[] Known);
    public State Capture() => new([.. rights.Values], [.. work], [.. known.Values]);

    public void Restore(State state)
    {
        static InvalidDataException Invalid() => new("Повреждены разрешения, назначения или подготовка смены.");
        if (state.Permissions.Length != rights.Count || state.Known.Length != known.Count) throw Invalid();
        foreach (var (p, original) in state.Permissions.Zip(rights.Values.ToArray()))
        {
            if (p?.Key != original.Key || p.Revision < 1 || p.Revision == 1 && p != original ||
                p.Revision > 1 && !scenario.PermissionAdmins.Any(a => a.Key == p.Key) &&
                    !(scenario.CommandModel && (p.Key.Kind is PermissionKind.AssignTask or PermissionKind.AmendOthers or PermissionKind.ManageFunction ||
                        actors[p.Key.Actor].Role == ActorRole.Leader)) ||
                IsData(p.Key) && p.Allowed != readData(p.Key)) throw Invalid();
            rights[p.Key] = p;
        }
        foreach (var f in initial)
        {
            var a = unit(f.Vehicle).Control.For(f.Function);
            if (a.Number < 1 || a.Active != (a.Actor != null) || a.Number == 1 && a.Actor != f.Actor ||
                a.Actor != null && !Allowed(new(a.Actor, PermissionKind.Candidate, f.Vehicle, f.Function)))
                throw Invalid();
        }
        work.Clear();
        foreach (var p in state.Preparations)
        {
            if (p?.Request is not { } h || p.RequestNumber is <= 0 or > uint.MaxValue ||
                p.StartedUs < 0 || p.StartedUs > now() || p.DueUs <= now() ||
                p.DueUs - p.StartedUs != scenario.HandoverUs || work.Count > 0 && work[^1].DueUs > p.DueUs ||
                !Allowed(new(p.Manager, PermissionKind.ManageFunction, h.Vehicle, h.Function))) throw Invalid();
            var current = unit(h.Vehicle).Control.For(h.Function);
            if (current.Number != h.ExpectedNumber || current.Actor == h.Candidate ||
                h.Candidate != null && !Allowed(new(h.Candidate, PermissionKind.Candidate, h.Vehicle, h.Function)) ||
                !Human(h.Candidate) && !Human(current.Actor) ||
                Human(h.Candidate) && work.Any(other => other.Request.Candidate == h.Candidate)) throw Invalid();
            work.Add(p);
        }

        // Restoring truth must never refresh a participant's last report.
        foreach (var (seen, original) in state.Known.Zip(known.Values.ToArray()))
        {
            if (seen?.Actor != original.Actor || !seen.Administered.SequenceEqual(original.Administered) ||
                seen.Controls.Any(a => a == null) || seen.Permissions.Any(p => p == null) ||
                seen.Controls.Length < original.Controls.Length || seen.Permissions.Length < original.Permissions.Length ||
                seen.Controls.DistinctBy(a => (a.Vehicle, a.Function)).Count() != seen.Controls.Length ||
                seen.Permissions.DistinctBy(p => p.Key).Count() != seen.Permissions.Length) throw Invalid();
            foreach (var a in seen.Controls)
            {
                if (!rights.ContainsKey(new(seen.Actor, PermissionKind.Candidate, a.Vehicle, a.Function)) &&
                    !rights.ContainsKey(new(seen.Actor, PermissionKind.ManageFunction, a.Vehicle, a.Function))) throw Invalid();
                var current = unit(a.Vehicle).Control.For(a.Function);
                if (a.Number < 1 || a.Number > current.Number || a.Number == current.Number && a.Actor != current.Actor ||
                    a.Actor != null && !rights.ContainsKey(new(a.Actor, PermissionKind.Candidate, a.Vehicle, a.Function)))
                    throw Invalid();
            }
            foreach (var p in seen.Permissions)
                if (!rights.TryGetValue(p.Key, out var current) || p.Revision < 1 || p.Revision > current.Revision ||
                    p.Revision == current.Revision && p != current ||
                    !CanSee(seen.Actor, p.Key) && !(p.Key.Kind == PermissionKind.Candidate && rights.ContainsKey(
                        new(seen.Actor, PermissionKind.ManageFunction, p.Key.Endpoint, p.Key.Function)))) throw Invalid();
            known[seen.Actor] = seen;
        }
    }
}
