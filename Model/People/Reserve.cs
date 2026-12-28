namespace Nrtk;

internal sealed partial class Staff
{
    public bool Absent(string id) => people.TryGetValue(id, out var p) &&
        (p.Data.InStock || p.Data.Reservation != null);

    public bool Available(string id) => people[id].Data is
        { Duty: Duty.Waiting, InStock: true, Reservation: null };

    public bool CanReturn(string id) => people[id].Duties == 0 && people[id].Data is
        { Duty: Duty.Waiting, InStock: false, Reservation: null };

    public bool Lost(string id) => people[id].Data.LostUs != null;

    // A recall blocks new work, but the person stays aboard until a trip starts.
    public void Reserve(string id, string order)
    {
        var p = people[id];
        p.Data = p.Data with { Reservation = order };
    }

    public void Depart(string id)
    {
        var p = people[id];
        if (p.Data.Vehicle == null) return; // Off-map post or recalled before boarding.
        p.Data = p.Data with { Vehicle = null };
        Refresh(p, force: true);
    }

    public void Cancel(string id, string order)
    {
        var p = people[id];
        if (p.Data.Reservation == order) p.Data = p.Data with { Reservation = null };
    }

    public void Activate(string id, string order, string? vehicle)
    {
        var p = people[id];
        if (p.Data.Reservation != order) throw new InvalidOperationException("Человек не зарезервирован по этой заявке.");
        p.Data = p.Data with { Reservation = null, InStock = false, Vehicle = vehicle };
        if (vehicle != null) Refresh(p, force: true);
    }

    public void Return(string id)
    {
        var p = people[id];
        p.Data = p.Data with { Reservation = null, InStock = true, Vehicle = p.Profile.Vehicle };
    }
}
