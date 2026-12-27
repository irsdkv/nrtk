namespace Nrtk;

public partial class Workshop
{
    // A preset with an explicit network cannot derive a route from a primary assignment.
    private Func<Scenario, Placement, Build, Scenario> RadioConnection()
    {
        var stations = Stations(Side).Select(t => t.Id).ToHashSet();
        var fleet = Fleet.ToHashSet();
        var devices = scenario.Terminals.Where(t => fleet.Contains(t.Vehicle) &&
            t.Addresses?.Contains(t.Vehicle) == true).Select(t => t.Id).ToHashSet();
        var wireless = scenario.Links.Where(l => l.Line == null &&
            !scenario.Networks.Any(w => w.Link == l.Id) && !scenario.Outages.Any(o => o.Link == l.Id)).ToArray();
        var pairs = (from down in wireless
                     where stations.Contains(down.From) && devices.Contains(down.To)
                     from up in wireless
                     where up.From == down.To && up.To == down.From
                     select (down, up)).ToArray();
        var route = SelectField("Радиосвязь", ["Без подключения",
            .. pairs.Select(p => $"{p.down.From} · общий канал с «{p.down.To}»")], 0);
        Note("Для связи со станцией нужна встроенная радиостанция. Полоса делится с выбранной машиной. Оператора и его права назначьте отдельно.");
        return (next, vehicle, build) =>
        {
            if (route.Selected == 0) return next;
            if (build.RemoteNodes != null || build.Design.Owner(FunctionKind.Radio) is not { } radio ||
                !build.Design.Installed(radio.Id))
                throw new InvalidDataException("Нужна сборка с установленной радиостанцией без выносных узлов.");
            var id = vehicle.Vehicle;
            var (down, up) = pairs[route.Selected - 1];
            var to = down with { Id = $"{down.From} → {id}", To = id };
            var reply = up with { Id = $"{id} → {up.To}", From = id };
            if (next.Terminals.Any(t => t.Id == id) || next.Links.Any(l => l.Id == to.Id || l.Id == reply.Id))
                throw new InvalidDataException("Такое имя уже используется в сети. Укажите другое имя экземпляра.");
            var terminal = new TerminalProfile(id, id, radio.Id, build.Radio.QueueBytes,
                Addresses: [id], TransmitWatts: build.Assembly.TransmitWatts);
            return next with { Terminals = [.. next.Terminals, terminal], Links = [.. next.Links, to, reply] };
        };
    }
}
