namespace Nrtk;

internal sealed partial class Staff
{
    internal sealed record Accrual(PersonState Data, long SinceUs, long AttentionUntilUs);
    internal sealed record State(Accrual[] People);

    public State Capture() => new([.. people.Values.Select(p => new Accrual(p.Data, p.SinceUs, p.AttentionUntilUs))]);

    public void Restore(State state, Preparation[] shifts, ActorView[] knowledge, Func<string, BattleUnit> unit)
    {
        static InvalidDataException Invalid() => new("Повреждены состояние людей или учёт рабочего времени.");
        if (state.People.Length != people.Count) throw Invalid();
        Schedule(initial: false, restoring: true);
        foreach (var (p, saved) in people.Values.Zip(state.People))
        {
            if (saved?.Data is not { } s || s.Id != p.Profile.Id || s.Side != p.Profile.Side ||
                (!p.Data.InStock && (s.Vehicle != p.Profile.Vehicle || s.InStock || s.Reservation != null)) ||
                s.InStock && s.Vehicle != null || (s.InStock || s.Reservation != null) && s.Job != null ||
                s.Vehicle != null && !scenario.Vehicles.Any(v => v.Vehicle == s.Vehicle && scenario.SideOf(v.Vehicle) == s.Side) ||
                saved.SinceUs < 0 || saved.SinceUs > now() || s.Fatigue is not (>= 0 and <= 1) ||
                s.SleepDebt is not (>= 0 and <= 1) || s.OnMapWorkUs < 0 || s.OffMapWorkUs < 0 ||
                !(s.EffortUs >= 0 && s.EffortUs <= (double)s.OnMapWorkUs + s.OffMapWorkUs) ||
                s.WaitUs < 0 || s.BreakUs < 0 || s.SleepUs < 0 ||
                (decimal)s.OnMapWorkUs + s.OffMapWorkUs + s.WaitUs + s.BreakUs + s.SleepUs != saved.SinceUs ||
                s.LostUs != null && (s.Vehicle == null || s.LostUs != saved.SinceUs)) throw Invalid();
            if (s.Vehicle is { } vehicle && s.LostUs == null &&
                unit(vehicle).Payload.Destroyed(unit(vehicle).Design.Root.Id)) throw Invalid();
            p.Data = s;
            p.SinceUs = saved.SinceUs;
            p.AttentionUntilUs = saved.AttentionUntilUs;
            if (p.AttentionUntilUs != 0 && (p.Role == null || p.AttentionUntilUs <= now() ||
                p.AttentionUntilUs - now() > ActionUs || s.Duty != Duty.Working || s.Job != null)) throw Invalid();
            p.Controls = 0;
            p.Tasks = knowledge.FirstOrDefault(a => a.Actor == s.Id)?.Brief.Tasks.Count(t => t.State == TaskState.Active) ?? 0;
            foreach (var v in scenario.Vehicles)
            foreach (var kind in FunctionProfile.Kinds)
                if (unit(v.Vehicle).Control.For(kind).Actor == s.Id)
                {
                    if (!p.Profile.Operator) throw Invalid();
                    p.Controls++;
                }
            if (Absent(s.Id) && (p.Duties != 0 || p.AttentionUntilUs != 0)) throw Invalid();
            bool preparing = shifts.Any(q => q.Request.Candidate == s.Id) && s.LostUs == null;
            if (preparing && (s.Job != Shift || !p.Profile.Operator) ||
                !preparing && s.Job != null && (!p.Profile.Technician || s.Job == Shift) ||
                s.Job != null && s.Duty != Duty.Working ||
                p.Current(now()) != s.Duty || p.Intensity(s.Duty) != s.Load) throw Invalid();
        }
    }
}
