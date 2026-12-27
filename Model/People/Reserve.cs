namespace Nrtk;

internal sealed partial class Staff
{
    public bool Available(string id) => people[id].Data is
        { Duty: Duty.Waiting, InStock: true, Reservation: null };

    public bool CanReturn(string id) => people[id].Data is
        { Duty: Duty.Waiting, InStock: false, Reservation: null };

    // Departing for the warehouse removes the on-map attachment immediately.
    // The same person stays unavailable until the return physically arrives.
    public void Reserve(string id, string order)
    {
        var p = people[id];
        bool leaving = p.Data.Vehicle != null;
        p.Data = p.Data with { Reservation = order, Vehicle = null };
        if (leaving) Refresh(p, force: true);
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
