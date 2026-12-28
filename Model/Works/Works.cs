using static System.FormattableString;

namespace Nrtk;

internal sealed partial class Works(Scenario scenario, Func<string, BattleUnit> unit,
    Staff staff, Stock stock, Journal journal, Func<long> now, Action<string, string> partReplaced)
{
    private const string ServiceJob = "Обслуживание · ";
    private readonly Dictionary<string, WorkSite> sites = scenario.WorkSites.ToDictionary(s => s.Id);
    private readonly List<WorkJob> jobs = [];
    private int first;
    public WorkJob[] Jobs => [.. jobs.Select(j => j.Stage == WorkStage.Working
        ? j with { RemainingUs = j.RemainingAt(now()) } : j)];
    public long NextUs { get; private set; } = long.MaxValue;

    public void Start()
    {
        foreach (var order in scenario.WorkOrders)
        {
            if (order.Kind == WorkKind.Charge) Charger(unit(order.Vehicle), order.Part, false);
            if (order.Item == null) jobs.Add(new(order, null, WorkStage.Waiting, now()));
        }
    }

    // Only the next operation enters the queue, in declaration order for this particular shipment.
    private WorkOrder? NextStep(StockRequest request, WorkOrder? previous)
    {
        var order = request.Order;
        var item = stock.Item(order.Item);
        var selected = request.Service?.WorkId ?? order.WorkId;
        if (item.Kind != StockKind.Equipment)
            return previous == null ? scenario.Alternatives(item, order.Recipient)
                .SingleOrDefault(w => selected == null || selected == w.Id) : null;
        var steps = scenario.WorkOrders.Where(w => w.Item == order.Item);
        if (previous != null) steps = steps.SkipWhile(w => w != previous).Skip(1);
        return steps.FirstOrDefault();
    }

    public bool Arrive(StockRef key) => Enqueue(key, null);

    private bool Enqueue(StockRef key, WorkOrder? previous)
    {
        var order = NextStep(stock.Find(key)!, previous);
        if (order == null) return false;
        jobs.Add(new(order, key, WorkStage.Waiting, now()));
        return true;
    }

    private void Finish(int index, WorkJob job, string detail)
    {
        if (job.Request is { } key && stock.Item(job.Order.Item!).Kind == StockKind.Equipment &&
            !Enqueue(key, job.Order)) stock.Ready(key);
        Update(index, job with { Stage = WorkStage.Completed, EndUs = now(), RemainingUs = 0 }, "work-end", detail);
    }

    private void Update(int index, WorkJob job, string kind, string detail, string? calculation = null)
    {
        jobs[index] = job with { Reason = detail,
            RequestedWorker = job.Stage == WorkStage.Waiting ? job.RequestedWorker : null };
        var w = job.Order;
        string part = w.Kind == WorkKind.RepairStock ? $"{w.Part} · {stock.Find(job.Request!.Value)!.RepairSerial}" :
            unit(w.Vehicle).Design.Get(w.Part).Profile.Name;
        string message = $"{w.Id} · {WorkOrder.Label(w.Kind)} · {part} · {detail}";
        // The admission calculation belongs only to the research journal, never to the warehouse report.
        journal.Add(now(), kind, w.Vehicle, calculation == null ? message : $"{message}\n{calculation}");
        if (job.Request is { } key && job.Stage is WorkStage.Working or WorkStage.Waiting)
            stock.ReportWork(key, job, message);
    }

    private string? Blocked(WorkOrder w, bool finishing = false)
    {
        if (w.Kind == WorkKind.RepairStock) return null; // Both the delivered kit and the spare are already held.
        var u = unit(w.Vehicle);
        if (!u.Present) return "Машины нет на карте";
        if (stock.Requests.Any(r => r.ReturnFrom != null && r.Order.Item == w.Vehicle))
            return "Машина ожидает отправки на склад";
        if (w.Kind == WorkKind.Repair && w.Part == u.Design.Root.Id && u.Payload.CarrierSpent)
            return "Одноразовый носитель израсходован";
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

    private void StartWork(int index, WorkJob job, long at, string? calculation = null)
    {
        var active = job with { PreviousWorker = null, HandoverUntilUs = null, StartedUs = at };
        var w = active.Order;
        if (w.Kind == WorkKind.Charge) Charger(unit(w.Vehicle), w.Part, true);
        Update(index, active, "work-start", Invariant($"{active.Worker} · до {active.EndUs / 1e6:0.######} с"), calculation);
        NextUs = Math.Min(NextUs, active.EndUs!.Value);
    }

    // Keep PreviousWorker on the paused job until work starts again. A part exchange
    // must still recheck the interrupted operation even if the worker was lost.
    private bool RestartRequired(WorkJob job, WorkSite site) =>
        site.HandoverUs == 0 && job.PreviousWorker is { } id && staff.Lost(id);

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
            bool cancelled = j.Request is { } key && stock.Find(key)?.ServiceStage != StockStage.Arrived;
            if (j.Worker is { } worker)
            {
                bool due = j.EndUs == t;
                bool interrupted = !staff.Working(worker, ServiceJob + w.Id) ||
                    !due && !staff.OnShift(worker) || Blocked(w, due) != null;
                if (!cancelled && !interrupted && !due)
                {
                    if (j.HandoverUntilUs == t) StartWork(i, j, t);
                    else NextUs = Math.Min(NextUs, j.HandoverUntilUs ?? j.EndUs!.Value);
                    continue;
                }
                Release(j);
                if (!cancelled && !interrupted)
                {
                    Finish(i, j, Apply(j));
                    continue;
                }
                // The final unit is credited only when the operation can actually settle.
                j = j with { RemainingUs = Math.Max(1, j.RemainingAt(t)) };
                if (!cancelled)
                {
                    var paused = j with
                    {
                        Stage = WorkStage.Waiting, Worker = null, StartedUs = null, EndUs = null,
                        PreviousWorker = j.PreviousWorker ?? worker, HandoverUntilUs = null
                    };
                    Update(i, paused, "work-wait", Invariant($"Перерыв · осталось {paused.RemainingUs / 1e6:0.######} с базовой работы"));
                }
            }
            if (cancelled)
                Update(i, j with { Stage = WorkStage.Cancelled, EndUs = t, HandoverUntilUs = null }, "work-cancel", "Поставка отозвана");
        }

        while (first < jobs.Count && jobs[first].Stage is WorkStage.Completed or WorkStage.Cancelled) first++;
        for (int i = first; i < jobs.Count; i++)
        {
            var j = jobs[i];
            if (j.Stage != WorkStage.Waiting) continue;
            var w = j.Order;
            var site = sites[w.Site];
            bool restart = RestartRequired(j, site);
            string? interruption = null;
            if (restart)
            {
                interruption = $"Техник «{j.PreviousWorker}» выбыл · сменщику придётся начать заново";
                if (j.RemainingUs < w.DurationUs)
                {
                    Update(i, j with { RemainingUs = w.DurationUs }, "work-wait", interruption);
                    j = jobs[i];
                }
            }
            else if (site.HandoverUs == 0 && j.PreviousWorker != null)
                interruption = $"Продолжить может только «{j.PreviousWorker}» · передача не предусмотрена";
            string? reason = Blocked(w);
            if (reason == null && w.Kind != WorkKind.RepairStock && jobs.Any(a => a.Stage == WorkStage.Working && a.Order.Vehicle == w.Vehicle))
                reason = "Машина на обслуживании";
            if (reason == null && jobs.Count(a => a.Stage == WorkStage.Working && a.Order.Site == w.Site) >= site.Slots)
                reason = "Нет свободного рабочего места";
            string? worker = reason == null ? staff.FindWorker(site.Side, site.Vehicle, j.RemainingUs,
                site.HandoverUs, restart ? null : j.PreviousWorker, j.RequestedWorker) : null;
            if (worker == null)
            {
                reason ??= j.RequestedWorker == null ? interruption ?? "Нет свободного техника на время работы" :
                    $"Назначенный техник «{j.RequestedWorker}» недоступен";
                if (j.Reason != reason) Update(i, j, "work-wait", reason);
                continue;
            }

            Assign(i, j, worker, t);
        }
    }

    private void Assign(int i, WorkJob j, string worker, long t)
    {
        var w = j.Order;
        var site = sites[w.Site];
        long handover = j.PreviousWorker != null && j.PreviousWorker != worker ? site.HandoverUs : 0;
        long start = t + handover;
        var (duration, calculation) = staff.BeginWork(worker, ServiceJob + w.Id, j.RemainingUs);
        long end = checked(start + duration);
        var assigned = j with { Stage = WorkStage.Working, Worker = worker, StartedUs = t, EndUs = end };
        if (handover == 0) StartWork(i, assigned, t, calculation);
        else
        {
            Update(i, assigned with { HandoverUntilUs = start }, "work-handover",
                Invariant($"Передача · {j.PreviousWorker} → {worker} · до {start / 1e6:0.######} с"), calculation);
            NextUs = Math.Min(NextUs, start);
        }
    }

    internal sealed record State(WorkJob[] Jobs, Dictionary<string, string> Serials);
    public State Capture() => new([.. jobs], new(serials));

    public void Restore(State state)
    {
        static InvalidDataException Invalid() => new("Повреждены очередь обслуживания или номера узлов.");
        var workers = staff.View().Where(p => p.Job != null && !staff.Prepared(p.Id))
            .ToDictionary(p => p.Id);
        Dictionary<StockRef, WorkJob> last = [];
        HashSet<string> vehicles = [], initial = [];
        foreach (var order in scenario.WorkOrders)
            if (order.Kind == WorkKind.Charge) Charger(unit(order.Vehicle), order.Part, false);
        foreach (var j in state.Jobs)
        {
            if (j?.Order is not { } w || !scenario.WorkOrders.Contains(w) || j.QueuedUs < 0 || j.QueuedUs > now() ||
                j.Request == null && (w.Item != null || !initial.Add(w.Id))) throw Invalid();
            if (j.Request is { } key)
            {
                var prior = last.GetValueOrDefault(key);
                if (w.Item == null || stock.Find(key) is not { } delivery || delivery.Order.Item != w.Item ||
                    delivery.Stage is StockStage.Reserved or StockStage.Preparing or StockStage.Transit or StockStage.Cancelled ||
                    NextStep(delivery, prior?.Order) != w ||
                    prior != null && (prior.Stage != WorkStage.Completed || prior.EndUs != j.QueuedUs)) throw Invalid();
                last[key] = j;
            }
            if (!Enum.IsDefined(j.Stage) || j.RemainingUs < 0 || j.RemainingUs > w.DurationUs ||
                (j.RemainingUs == 0) != (j.Stage == WorkStage.Completed) ||
                j.PreviousWorker != null && !scenario.People.Any(p => p.Id == j.PreviousWorker &&
                    p.Side == sites[w.Site].Side && p.Technician) ||
                j.RequestedWorker != null && (j.Stage != WorkStage.Waiting ||
                    !scenario.People.Any(p => p.Id == j.RequestedWorker && p.Technician && p.Side == sites[w.Site].Side)) ||
                j.HandoverUntilUs != null && j.Stage != WorkStage.Working) throw Invalid();
            if (j.Stage is WorkStage.Working or WorkStage.Waiting && j.Request is { } request &&
                (stock.Find(request) is not { ServiceStage: StockStage.Arrived } arrival ||
                    arrival.ReturnFrom != null && j.Stage == WorkStage.Working)) throw Invalid();
            if (j.Stage == WorkStage.Working)
            {
                if (j.Worker == null || !workers.Remove(j.Worker, out var worker) || worker.Job != ServiceJob + w.Id ||
                    worker.Side != sites[w.Site].Side || worker.Vehicle != sites[w.Site].Vehicle ||
                    w.Kind != WorkKind.RepairStock && !vehicles.Add(w.Vehicle) || j.StartedUs == null || j.StartedUs < j.QueuedUs || j.StartedUs > now() ||
                    j.EndUs == null || j.EndUs <= now()) throw Invalid();
                long duration = j.EndUs.Value - (j.HandoverUntilUs ?? j.StartedUs.Value);
                if (duration < j.RemainingUs || duration > 2 * j.RemainingUs ||
                    (j.PreviousWorker == null) != (j.HandoverUntilUs == null)) throw Invalid();
                if (j.HandoverUntilUs is long handover)
                {
                    if (j.PreviousWorker == j.Worker || handover <= now() ||
                        handover - j.StartedUs != sites[w.Site].HandoverUs) throw Invalid();
                }
                else if (w.Kind == WorkKind.Charge) Charger(unit(w.Vehicle), w.Part, true);
                NextUs = Math.Min(NextUs, j.HandoverUntilUs ?? j.EndUs.Value);
            }
            else if (j.Stage == WorkStage.Waiting && (j.Worker != null || j.StartedUs != null || j.EndUs != null) ||
                j.Stage is WorkStage.Completed or WorkStage.Cancelled &&
                    (j.EndUs == null || j.EndUs < j.QueuedUs || j.EndUs > now()))
                throw Invalid();
            jobs.Add(j);
        }
        foreach (var r in stock.Requests)
        {
            var j = last.GetValueOrDefault(r.Order.Key);
            var firstStep = NextStep(r, null);
            if (r.RepairSerial != null && (r.Stage == StockStage.Used) != (j?.Stage == WorkStage.Completed))
                throw Invalid();
            if (r.Exchange != null && (r.Stage is not (StockStage.Returning or StockStage.Returned) ||
                j is not { Stage: WorkStage.Completed, Order.Kind: WorkKind.Replace, Worker: not null } ||
                j.EndUs != r.Exchange.AtUs || r.ChangedUs < r.Exchange.AtUs || r.Service?.Worker != j.Worker))
                throw Invalid();
            if (firstStep == null) continue;
            if (r.ServiceStage == StockStage.Arrived && r.Service is { } assignment && (j == null ||
                assignment.WorkId != j.Order.Id || assignment.Worker != (j.Worker ?? j.RequestedWorker) ||
                assignment.Working != (j.Stage == WorkStage.Working) || assignment.Handover != (j.HandoverUntilUs != null)))
                throw Invalid();
            if (r.ServiceStage == StockStage.Arrived && j?.Stage is not (WorkStage.Waiting or WorkStage.Working) ||
                j?.Stage == WorkStage.Completed && NextStep(r, j.Order) != null) throw Invalid();
            // A previous single charge can have ended as cancelled when a full battery was fitted.
            if (r.ServiceStage == StockStage.Ready && stock.Item(r.Order.Item).Kind == StockKind.Equipment &&
                j?.Stage != WorkStage.Completed && !(j is { Order.Kind: WorkKind.Charge, PreviousWorker: not null } &&
                    firstStep == j.Order && NextStep(r, j.Order) == null)) throw Invalid();
        }
        if (workers.Count > 0 || initial.Count != scenario.WorkOrders.Count(w => w.Item == null) ||
            sites.Values.Any(s => jobs.Count(j => j.Stage == WorkStage.Working && j.Order.Site == s.Id) > s.Slots))
            throw Invalid();
        foreach (var (slot, serial) in state.Serials) serials.Add(slot, serial);
        foreach (var w in scenario.WorkOrders.Where(w => w.Kind == WorkKind.Replace))
        {
            var build = unit(w.Vehicle).Build;
            if (!WorkOrder.Accepts(build, build.Design.Get(w.Part), w.Kind, stock.Item(w.Item!), w.Vehicle, stock.Catalog))
                throw Invalid();
        }
        // A later swap can move either serial again. Verify receipts in completion order,
        // including moves from older saves where the exchange has no receipt.
        var installed = slotModels.Keys.ToDictionary(slot => slot);
        var shelves = scenario.Stock.Where(i => i.Spare != null).ToDictionary(i => i.Id, i => i.Spare!.Serial);
        foreach (var job in jobs.Where(j => j.Stage == WorkStage.Completed && j.Order.Kind == WorkKind.Replace)
                     .OrderBy(j => j.EndUs))
        {
            string slot = Spare.OriginalSerial(job.Order.Vehicle, job.Order.Part);
            string item = job.Order.Item!;
            if (stock.Find(job.Request!.Value)!.Exchange is { } swap &&
                (swap.InstalledSerial != shelves[item] || swap.RemovedSerial != installed[slot])) throw Invalid();
            (installed[slot], shelves[item]) = (shelves[item], installed[slot]);
        }
        // Every serial keeps its source profile, even when a compatible slot has a different key.
        var expected = slotModels.Concat(spareModels).ToDictionary();
        if (serials.Keys.Any(k => !slotModels.ContainsKey(k))) throw Invalid();
        foreach (var (slot, model) in slotModels)
            if (!expected.Remove(serials.GetValueOrDefault(slot, slot), out var source) ||
                !stock.Catalog.Interchangeable(source, model)) throw Invalid();
        foreach (var item in scenario.Stock.Where(i => i.Spare != null))
        {
            var spare = stock.Item(item.Id).Spare!;
            if (!expected.Remove(spare.Serial, out var source) || source != spare.Model) throw Invalid();
        }
    }
}
