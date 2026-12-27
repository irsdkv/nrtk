namespace Nrtk;

public sealed partial class Episode
{
    // A managed permission changes the same grant used at actual receipt.
    private bool ReadPermission(PermissionKey key)
    {
        if (key.Kind is PermissionKind.Live or PermissionKind.Telemetry)
        {
            var feed = KnowledgeOf(key.Actor).Access(key.Scope!)!;
            return key.Kind == PermissionKind.Live ? feed.Live : feed.Telemetry;
        }
        var grant = board.Grant(key.Actor, key.Scope!);
        return key.Kind switch
        {
            PermissionKind.BoardPublish => grant.Publish,
            PermissionKind.BoardRead => grant.Read,
            PermissionKind.BoardEdit => grant.Edit,
            _ => throw new InvalidOperationException()
        };
    }

    private void ApplyPermission(Permission change)
    {
        var (key, allow, _) = change;
        if (key.Kind is PermissionKind.Live or PermissionKind.Telemetry)
        {
            var known = KnowledgeOf(key.Actor);
            var feed = known.Access(key.Scope!)!;
            known.SetFeed(key.Kind == PermissionKind.Live
                ? feed with { Live = allow } : feed with { Telemetry = allow });
            return;
        }
        var grant = board.Grant(key.Actor, key.Scope!);
        board.SetGrant(key.Kind switch
        {
            PermissionKind.BoardPublish => grant with { Publish = allow },
            PermissionKind.BoardRead => grant with { Read = allow },
            PermissionKind.BoardEdit => grant with { Edit = allow },
            _ => throw new InvalidOperationException()
        });
    }
}
