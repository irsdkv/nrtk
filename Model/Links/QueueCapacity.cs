namespace Nrtk;

public sealed partial class Episode
{
    // Validate one empty-queue slot per configured transfer. Concurrent copies,
    // retries and lost routes are runtime outcomes, not scenario errors.
    private void ValidateQueueCapacity()
    {
        var mail = Scenario.Mail;
        var managed = Scenario.PermissionAdmins.Select(a => a.Key).ToHashSet();
        void Check(string from, string to, int bytes, bool confirm = false)
        {
            if (from == to || !delivery.Remote(from, to) || terminals.Resolve(from) is not { } source) return;
            var target = terminals.Resolve(to);
            transport.CheckCapacity(source, target, bytes);
            if (confirm && target != null) transport.CheckCapacity(target, source, mail.AckBytes);
        }

        foreach (var actor in Scenario.Actors)
        {
            foreach (var feed in KnowledgeOf(actor.Actor).View(0).Feeds)
            {
                if (Local(actor.Actor, feed.Source)) continue;
                bool Managed(PermissionKind kind) => managed.Contains(new(actor.Actor, kind, actor.Actor, Scope: feed.Source));
                if (feed.Telemetry || Managed(PermissionKind.Telemetry))
                    Check(feed.Source, actor.Actor, Unit(feed.Source).Build.Radio.ReadingBytes);
                if (feed.Live || Managed(PermissionKind.Live))
                    Check(feed.Source, actor.Actor,
                        Scenario.Live.PortionBytes(actor.Vehicle == feed.Source && actor.Interpretation != null));
            }
            foreach (var entry in actor.Addresses.Where(a => a.CanSend))
            {
                var group = Scenario.Groups.FirstOrDefault(g => g.Name == entry.Address);
                foreach (var recipient in group?.Members ?? [entry.Address])
                    Check(actor.Actor, recipient, mail.MessageBytes, confirm: true);
            }
        }

        foreach (var service in Scenario.Boards)
            foreach (var grant in service.Grants)
            {
                bool Managed(PermissionKind kind) => managed.Contains(new(grant.Actor, kind, service.Address, Scope: grant.Scope));
                bool writes = grant.Publish || grant.Edit || Managed(PermissionKind.BoardPublish) || Managed(PermissionKind.BoardEdit);
                if (!grant.Read && !writes && !Managed(PermissionKind.BoardRead)) continue;
                Check(grant.Actor, service.Address, mail.MessageBytes, writes);
                Check(service.Address, grant.Actor, mail.MessageBytes);
            }
        foreach (var report in Scenario.Reports) Check(report.Source, report.Recipient, mail.MessageBytes);

        foreach (var permission in controls.Permissions)
        {
            var key = permission.Key;
            if (!permission.Allowed && !managed.Contains(key) || Local(key.Actor, key.Endpoint)) continue;
            if (key.Kind == PermissionKind.Candidate)
                Check(key.Actor, key.Endpoint, Unit(key.Endpoint).Build.Radio.CommandBytes, Actor(key.Actor).ConfirmCommands);
            if (key.Kind is PermissionKind.ManageFunction or PermissionKind.IssueStock)
                Check(key.Actor, key.Endpoint, mail.MessageBytes, confirm: true);
            if (key.Kind is PermissionKind.Candidate or PermissionKind.ManageFunction or PermissionKind.IssueStock)
                Check(key.Endpoint, key.Actor, mail.MessageBytes);
        }
        foreach (var admin in Scenario.PermissionAdmins)
        {
            var endpoint = admin.Key.Endpoint;
            if (!Local(admin.Actor, endpoint))
            {
                Check(admin.Actor, endpoint, mail.MessageBytes, confirm: true);
                Check(endpoint, admin.Actor, mail.MessageBytes);
            }
            if (!Local(admin.Key.Actor, endpoint)) Check(endpoint, admin.Key.Actor, mail.MessageBytes);
        }
    }
}
