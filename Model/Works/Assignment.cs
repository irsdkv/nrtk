namespace Nrtk;

internal sealed partial class Works
{
    private void Release(WorkJob job)
    {
        if (job.Worker == null) return;
        staff.EndWork(job.Worker, ServiceJob + job.Order.Id);
        if (job.Order.Kind == WorkKind.Charge) Charger(unit(job.Order.Vehicle), job.Order.Part, false);
    }

    // Stock has checked authority, the original shipment and its service revision.
    public string? Reassign(StockRequest request, WorkChange change)
    {
        long t = now();
        var key = request.Order.Key;
        int index = jobs.FindIndex(first, j => j.Request == key && j.Stage is WorkStage.Waiting or WorkStage.Working);
        if (index < 0 || jobs[index].EndUs <= t) return "Работа уже изменилась. Запросите учёт";
        var job = jobs[index];
        if (job.HandoverUntilUs != null) return "Передача уже идёт";
        bool redirect = job.Order.Id != change.WorkId;
        if (redirect && request.RepairSerial != null)
            return "Для ремонта другой детали отмените заявку и выберите другой экземпляр";
        var target = redirect ? scenario.Alternatives(stock.Item(request.Order.Item), request.Order.Recipient)
            .FirstOrDefault(w => w.Id == change.WorkId) : job.Order;
        if (target == null) return "Этот запас не подходит для выбранной работы или машины";

        var site = sites[target.Site];
        bool restart = redirect || RestartRequired(job, site);
        string? previous = restart ? null : job.Worker ?? job.PreviousWorker;
        long remaining = restart ? target.DurationUs : job.RemainingAt(t);
        if (!redirect && (job.Worker != null ? change.Worker == null || change.Worker == job.Worker
            : change.Worker == job.RequestedWorker)) return "Выберите другого техника";
        if (previous != null && change.Worker != null && previous != change.Worker && site.HandoverUs == 0)
            return "Передача работы в этой мастерской не предусмотрена";
        if (change.Worker != null && !staff.Workers(site.Side, site.Vehicle, remaining, site.HandoverUs, previous)
            .Contains(change.Worker)) return "Техник занят или недоступен";

        // Validate before releasing anything. A different job can use the same material, never the labor.
        if (redirect)
        {
            Release(job);
            journal.Add(t, "work-cancel", job.Order.Vehicle, $"{job.Order.Id} · запас передан на работу «{target.Id}»");
            jobs.RemoveAt(index);
            index = jobs.Count;
            job = new(target, key, WorkStage.Waiting, t);
            jobs.Add(job);
        }
        else if (job.Worker != null)
        {
            Release(job);
            Assign(index, job with { PreviousWorker = previous, RemainingUs = remaining }, change.Worker!, t);
            return null;
        }

        Update(index, job with { RequestedWorker = change.Worker }, "work-wait",
            change.Worker == null ? "Первый свободный техник" : $"Назначен техник · {change.Worker}");
        return null;
    }
}
