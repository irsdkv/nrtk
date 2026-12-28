using static System.FormattableString;

namespace Nrtk;

internal sealed partial class Works(Scenario scenario, Func<string, BattleUnit> unit,
    Staff staff, Stock stock, Journal journal, Func<long> now, Action<string, string> partReplaced)
{
    private const string ServiceJob = "Обслуживание · ";
    private readonly Dictionary<string, WorkSite> sites = scenario.WorkSites.ToDictionary(s => s.Id);
    private readonly List<WorkJob> jobs = [];
    private int first;
    public WorkJob[] Jobs => [.. jobs];
    public long NextUs { get; private set; } = long.MaxValue;

    public void Start()
    {
        foreach (var order in scenario.WorkOrders)
        {
            if (order.Kind == WorkKind.Charge) Charger(unit(order.Vehicle), order.Part, false);
            if (order.Item == null) jobs.Add(new(order, null, WorkStage.Waiting, now()));
        }
    }

    public bool Arrive(StockRef key)
    {
        var request = stock.Find(key)!;
        var order = scenario.WorkOrders.FirstOrDefault(w => w.Item == request.Order.Item);
        if (order == null) return false;
        jobs.Add(new(order, key, WorkStage.Waiting, now()));
        return true;
    }

    private void Update(int index, WorkJob job, string kind, string detail)
    {
        jobs[index] = job with { Reason = detail };
        var w = job.Order;
        string part = unit(w.Vehicle).Design.Get(w.Part).Profile.Name;
        string message = $"{w.Id} · {WorkOrder.Label(w.Kind)} · {part} · {detail}";
        journal.Add(now(), kind, w.Vehicle, message);
        if (job.Request is { } key && job.Stage is WorkStage.Working or WorkStage.Waiting)
            stock.Wait(key, message);
    }

    private string? Blocked(WorkOrder w, BattleUnit u, bool finishing = false)
    {
        if (!u.Present) return "Машины нет на карте";
        if (sites[w.Site].Vehicle is { } vehicle && !unit(vehicle).Present)
            return "Мастерской нет на карте";
        if (w.Kind == WorkKind.Install)
            return u.Design.OnBoard(w.Part) && u.Design.Get(w.Part).Parent is { } parent && u.Design.Installed(parent)
                ? null : "Узел не на креплении";
        if (!u.Design.Installed(w.Part)) return "Узел не установлен";
        if (w.Kind is WorkKind.Inspect or WorkKind.Charge && !u.Payload.Operational(w.Part))
            return "Узел неисправен, требуется восстановление";
        if (w.Kind == WorkKind.Charge && !finishing && !CanCharge(u, w.Part)) return "Нет мощности для зарядки";
        if (w.Kind == WorkKind.Replace && stock.Item(w.Item!).Spare!.Durability == 0)
            return "Запасная часть неисправна";
        return null;
    }

    // Free all due workers and places before scanning admissions in queue order.
    // A missing resource blocks its own job only. A cancelled delivery can no
    // longer pay for work, even if it leaves on the completion boundary.
    public void Advance()
    {
        if (first == jobs.Count) return;
        long t = now();
        NextUs = long.MaxValue;
        for (int i = first; i < jobs.Count; i++)
        {
            var j = jobs[i];
            if (j.Stage is not (WorkStage.Working or WorkStage.Waiting)) continue;
            var w = j.Order;
            bool cancelled = j.Request is { } key && stock.Find(key)?.Stage != StockStage.Arrived;
            if (j.Worker is { } worker)
            {
                var u = unit(w.Vehicle);
                bool interrupted = !staff.Working(worker, ServiceJob + w.Id) || Blocked(w, u, j.EndUs == t) != null;
                if (!cancelled && !interrupted && j.EndUs > t)
                {
                    NextUs = Math.Min(NextUs, j.EndUs.Value);
                    continue;
                }
                staff.EndWork(worker, ServiceJob + w.Id);
                if (w.Kind == WorkKind.Charge) Charger(u, w.Part, false);
                if (!cancelled)
                {
                    if (interrupted)
                        Update(i, new(w, j.Request, WorkStage.Waiting, j.QueuedUs), "work-wait", "Обслуживание прервано");
                    else
                        Update(i, j with { Stage = WorkStage.Completed }, "work-end", Complete(j));
                }
            }
            if (cancelled)
                Update(i, j with { Stage = WorkStage.Cancelled, EndUs = t }, "work-cancel", "Поставка отозвана");
        }

        while (first < jobs.Count && jobs[first].Stage is WorkStage.Completed or WorkStage.Cancelled) first++;
        for (int i = first; i < jobs.Count; i++)
        {
            var j = jobs[i];
            if (j.Stage != WorkStage.Waiting) continue;
            var w = j.Order;
            var site = sites[w.Site];
            string? reason = Blocked(w, unit(w.Vehicle));
            if (reason == null && jobs.Any(a => a.Stage == WorkStage.Working && a.Order.Vehicle == w.Vehicle))
                reason = "Машина на обслуживании";
            if (reason == null && jobs.Count(a => a.Stage == WorkStage.Working && a.Order.Site == w.Site) >= site.Slots)
                reason = "Нет свободного рабочего места";
            string? worker = reason == null ? staff.FindWorker(site.Side, site.Vehicle, w.DurationUs) : null;
            if (worker == null)
            {
                reason ??= "Нет свободного техника на время работы";
                if (j.Reason != reason) Update(i, j, "work-wait", reason);
                continue;
            }

            long end = checked(t + staff.BeginWork(worker, ServiceJob + w.Id, w.DurationUs));
            if (w.Kind == WorkKind.Charge) Charger(unit(w.Vehicle), w.Part, true);
            Update(i, j with { Stage = WorkStage.Working, Worker = worker, StartedUs = t, EndUs = end },
                "work-start", Invariant($"{worker} · до {end / 1e6:0.######} с"));
            NextUs = Math.Min(NextUs, end);
        }
    }

    internal sealed record State(WorkJob[] Jobs, Dictionary<string, string> Serials);
    public State Capture() => new(Jobs, new(serials));

    public void Restore(State state)
    {
        static InvalidDataException Invalid() => new("Повреждены очередь обслуживания или номера узлов.");
        var workers = staff.View().Where(p => p.Job != null && !staff.Prepared(p.Id))
            .ToDictionary(p => p.Id);
        HashSet<StockRef> requests = [];
        HashSet<string> vehicles = [], initial = [];
        foreach (var order in scenario.WorkOrders)
            if (order.Kind == WorkKind.Charge) Charger(unit(order.Vehicle), order.Part, false);
        foreach (var j in state.Jobs)
        {
            if (j?.Order is not { } w || !scenario.WorkOrders.Contains(w) || j.QueuedUs < 0 || j.QueuedUs > now() ||
                j.Request is { } key && (w.Item == null || !requests.Add(key) || stock.Find(key)?.Order.Item != w.Item) ||
                j.Request == null && (w.Item != null || !initial.Add(w.Id))) throw Invalid();
            if (j.Stage is WorkStage.Working or WorkStage.Waiting && j.Request is { } request &&
                stock.Find(request)?.Stage != StockStage.Arrived) throw Invalid();
            if (j.Stage == WorkStage.Working)
            {
                if (j.Worker == null || !workers.Remove(j.Worker, out var worker) || worker.Job != ServiceJob + w.Id ||
                    worker.Side != sites[w.Site].Side || worker.Vehicle != sites[w.Site].Vehicle ||
                    !vehicles.Add(w.Vehicle) || j.StartedUs == null || j.StartedUs < j.QueuedUs || j.StartedUs > now() ||
                    j.EndUs == null || j.EndUs <= now()) throw Invalid();
                NextUs = Math.Min(NextUs, j.EndUs.Value);
                if (w.Kind == WorkKind.Charge) Charger(unit(w.Vehicle), w.Part, true);
            }
            else if (j.Stage == WorkStage.Waiting && (j.Worker != null || j.StartedUs != null || j.EndUs != null) ||
                j.Stage is WorkStage.Completed or WorkStage.Cancelled && (j.EndUs == null || j.EndUs > now()))
                throw Invalid();
            jobs.Add(j);
        }
        if (stock.Requests.Any(r => r.Stage == StockStage.Arrived && !requests.Contains(r.Order.Key) &&
                scenario.WorkOrders.Any(w => w.Item == r.Order.Item)) ||
            workers.Count > 0 || initial.Count != scenario.WorkOrders.Count(w => w.Item == null) ||
            sites.Values.Any(s => jobs.Count(j => j.Stage == WorkStage.Working && j.Order.Site == s.Id) > s.Slots))
            throw Invalid();
        foreach (var (slot, serial) in state.Serials) serials.Add(slot, serial);
        Dictionary<string, string> slots = [];
        foreach (var w in scenario.WorkOrders.Where(w => w.Kind == WorkKind.Replace))
        {
            var build = unit(w.Vehicle).Build;
            if (!WorkOrder.Accepts(build, build.Design.Get(w.Part), w.Kind, stock.Item(w.Item!), w.Vehicle, stock.Catalog))
                throw Invalid();
            slots[Spare.OriginalSerial(w.Vehicle, w.Part)] = WorkOrder.Model(build, w.Part);
        }
        // Every serial keeps its source profile, even when a compatible slot has a different key.
        var expected = slots.Concat(spareModels).ToDictionary();
        if (serials.Keys.Any(k => !slots.ContainsKey(k))) throw Invalid();
        foreach (var (slot, model) in slots)
            if (!expected.Remove(serials.GetValueOrDefault(slot, slot), out var source) ||
                !stock.Catalog.Interchangeable(source, model)) throw Invalid();
        foreach (var item in scenario.Stock.Where(i => i.Spare != null))
        {
            var spare = stock.Item(item.Id).Spare!;
            if (!expected.Remove(spare.Serial, out var source) || source != spare.Model) throw Invalid();
        }
    }
}
