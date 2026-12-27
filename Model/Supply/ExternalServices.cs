namespace Nrtk;

// Each observation or impact is one finite, scheduled opportunity. No outside
// platform is simulated. A network window limits an existing physical link.
public sealed record NetworkWindow(string Link, long OpenUs, long CloseUs);
public sealed record ExternalReport(string Source, string Recipient, long AtUs, Point Center,
    double RadiusM, double ErrorM, double Chance, bool Radio = false);
public sealed record ExternalImpact(string Source, long AtUs, Point Center, double RadiusM, double Damage, double Chance);

public sealed partial record Scenario
{
    public NetworkWindow[] Networks { get; init; } = [];
    public ExternalReport[] Reports { get; init; } = [];
    public ExternalImpact[] Impacts { get; init; } = [];
}

public sealed partial class Episode
{
    private void ValidateServices()
    {
        var links = new HashSet<string>();
        foreach (var w in Scenario.Networks)
            if (w == null || !links.Add(w.Link) || w.OpenUs < 0 || w.CloseUs <= w.OpenUs ||
                !Scenario.Links.Any(l => l.Id == w.Link && l.Line == null))
                throw new InvalidDataException("Задайте одно окно внешней сети для существующего беспроводного канала.");
        bool Valid(long at, Point point, double radius, double chance) =>
            at >= 0 && Terrain.Contains(point) && radius > 0 && double.IsFinite(radius) && chance is >= 0 and <= 1;
        foreach (var r in Scenario.Reports)
            if (r == null || !Valid(r.AtUs, r.Center, r.RadiusM, r.Chance) || r.ErrorM <= 0 || !double.IsFinite(r.ErrorM) ||
                !Scenario.Boards.Any(b => b.Address == r.Source &&
                    Scenario.Actors.Any(a => a.Actor == r.Recipient && a.Side == b.Side)))
                throw new InvalidDataException("Проверьте источник, получателя, время, область, вероятность и ошибку внешнего наблюдения.");
        foreach (var e in Scenario.Impacts)
            if (e == null || !Valid(e.AtUs, e.Center, e.RadiusM, e.Chance) || e.Damage <= 0 || !double.IsFinite(e.Damage) ||
                !Scenario.Boards.Any(b => b.Address == e.Source))
                throw new InvalidDataException("Проверьте источник, время, область, вероятность и силу внешнего воздействия.");
    }

    private bool NetworkOpen(string link)
    {
        foreach (var w in Scenario.Networks)
            if (w.Link == link) return w.OpenUs <= NowUs && NowUs < w.CloseUs;
        return true;
    }

    // Checkpoints are taken after all events at NowUs. Resume advances to the
    // next event strictly after this timestamp, including delayed mail already in transit.
    private long NextServiceUs()
    {
        long next = long.MaxValue;
        foreach (var w in Scenario.Networks)
        {
            if (w.OpenUs > NowUs) next = Math.Min(next, w.OpenUs);
            else if (w.CloseUs > NowUs) next = Math.Min(next, w.CloseUs);
        }
        foreach (var r in Scenario.Reports) if (r.AtUs > NowUs) next = Math.Min(next, r.AtUs);
        foreach (var e in Scenario.Impacts) if (e.AtUs > NowUs) next = Math.Min(next, e.AtUs);
        return next;
    }

    private void ApplyServices()
    {
        foreach (var w in Scenario.Networks)
            if (NowUs == w.OpenUs || NowUs == w.CloseUs)
                journal.Add(NowUs, "service-network", w.Link,
                    NowUs == w.OpenUs ? "Начало окна внешней сети" : "Конец окна внешней сети");
        foreach (var r in Scenario.Reports)
            if (r.AtUs == NowUs) ReportContact(r);
        foreach (var e in Scenario.Impacts)
        {
            if (e.AtUs != NowUs) continue;
            long id = delivery.NextId(e.Source);
            journal.Add(NowUs, "service-impact", e.Source, "Внешнее воздействие по заданной области", id);
            var order = new Command(id, e.Source, e.Source, FunctionKind.Payload, e.Center, NowUs, NowUs);
            var profile = new EffectProfile(new("Внешнее воздействие", 1, 1, e.Chance),
                new("Событие сценария", 1, 1), new(e.Damage, 0, e.RadiusM));
            new PendingEffect(order, e.Center, NowUs, profile).Resolve(
                units.Select(u => new ImpactTarget(u.Vehicle, u.Design, u.World, u.Payload)),
                Terrain, random, journal, Fields);
        }
    }

    private void ReportContact(ExternalReport report)
    {
        var side = Actor(report.Recipient).Side;
        IEnumerable<Transform3> candidates = report.Radio
            ? nodes.Where(n => transport.Emitting(n.Id)).Select(n => terminals.Endpoint(n.Id))
                .Where(source => source.Side != side).Select(source => source.Position)
            : units.Where(u => u.Side != side).Select(u => u.Position);
        string kind = report.Radio ? "Внешняя радиоразведка" : "Внешнее наблюдение";
        foreach (var source in candidates)
        {
            Point at = new(source.X, source.Y);
            if (report.Center.DistanceTo(at) > report.RadiusM) continue;
            double chance = report.Chance;
            if (!report.Radio)
            {
                var sky = Scenario.Environment.At(NowUs);
                chance *= (1 - sky.Fog) * (1 - sky.Clouds) * Fields.Light(at, source.Z, NowUs, sky.Daylight);
            }
            if (!Signal.Succeeds(chance, random)) continue;
            var estimate = new Contact(report.Source, NowUs, Signal.Estimate(at, report.ErrorM, random), report.ErrorM);
            var mail = Scenario.Mail;
            var id = delivery.Send(report.Source, report.Recipient, new(Text: kind, Forwarded: estimate),
                mail.MessageBytes, mail.LifetimeUs);
            journal.Add(NowUs, "service-report", report.Source, id == null
                ? $"{kind} · отправка недоступна" : $"{kind} · сообщение для {report.Recipient}", id);
            return;
        }
        journal.Add(NowUs, "service-report", report.Source, $"{kind} · нет отметки");
    }
}
