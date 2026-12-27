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

internal static class VehicleLink
{
    // The two directions have separate budgets. Use the widest available
    // directed path, never sum parallel routes into a new radio capacity.
    public static double DataRate(AssemblyDesign design, string from, string to, Func<string, bool> available)
    {
        if (!available(from)) return 0;
        var rates = new Dictionary<string, double> { [from] = double.PositiveInfinity };
        var pending = new Queue<string>();
        pending.Enqueue(from);
        while (pending.TryDequeue(out var id))
        {
            foreach (var edge in design.Connections)
            {
                if (edge.Service != Service.Data || edge.From != id || !available(edge.To)) continue;
                double limit = Math.Min(design.PortOf(id, edge.FromPort).BytesPerSecond,
                    design.PortOf(edge.To, edge.ToPort).BytesPerSecond);
                double rate = Math.Min(rates[id], limit);
                if (rate <= rates.GetValueOrDefault(edge.To)) continue;
                rates[edge.To] = rate;
                if (edge.To != to) pending.Enqueue(edge.To);
            }
        }
        return rates.GetValueOrDefault(to);
    }
}
