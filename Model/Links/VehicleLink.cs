namespace Nrtk;

public sealed record RadioProfile(int BytesPerSecond, int CommandBytes, int ReadingBytes,
    long LatencyUs, long LifetimeUs, int QueueBytes)
{
    public void Validate()
    {
        if (BytesPerSecond <= 0 || CommandBytes <= 0 || ReadingBytes <= 0 ||
            LatencyUs < 0 || LifetimeUs <= 0 || QueueBytes < Math.Max(CommandBytes, ReadingBytes))
            throw new ArgumentException("Проверьте скорость, объёмы, задержку и срок доставки радиосвязи.");
    }
}

internal readonly record struct DataPort(string Vehicle, string Part, string Port, bool Outgoing)
{
    public static void Add(List<DataPort> path, string vehicle, Connection edge)
    {
        path.Add(new(vehicle, edge.From, edge.FromPort, true));
        path.Add(new(vehicle, edge.To, edge.ToPort, false));
    }
}

internal static class VehicleLink
{
    // The two directions have separate budgets. Use the widest available
    // directed path, never sum parallel routes into a new radio capacity.
    public static double DataRate(AssemblyDesign design, string from, string to, Func<string, bool> available,
        string vehicle = "", List<DataPort>? ports = null)
    {
        if (!available(from)) return 0;
        var rates = new Dictionary<string, (double Rate, Connection? Via)> { [from] = (double.PositiveInfinity, null) };
        var pending = new Queue<string>();
        pending.Enqueue(from);
        while (pending.TryDequeue(out var id))
        {
            foreach (var edge in design.Connections)
            {
                if (edge.Service != Service.Data || edge.From != id || !available(edge.To)) continue;
                double limit = Math.Min(design.PortOf(id, edge.FromPort).BytesPerSecond,
                    design.PortOf(edge.To, edge.ToPort).BytesPerSecond);
                double rate = Math.Min(rates[id].Rate, limit);
                if (rate <= rates.GetValueOrDefault(edge.To).Rate) continue;
                rates[edge.To] = (rate, edge);
                if (edge.To != to) pending.Enqueue(edge.To);
            }
        }
        if (!rates.TryGetValue(to, out var result)) return 0;
        if (ports != null)
            for (var edge = result.Via; edge != null; edge = rates[edge.From].Via)
                DataPort.Add(ports, vehicle, edge);
        return result.Rate;
    }
}
