namespace Nrtk;

public sealed partial record Scenario
{
    public IEnumerable<Permission> TaskDefaults()
    {
        foreach (var actor in Actors)
        {
            if (actor.Superior is not { } superior) continue;
            var key = new PermissionKey(superior, PermissionKind.AssignTask, actor.Actor);
            if (!Permissions.Any(p => p.Key == key)) yield return new(key);
        }
    }
}
