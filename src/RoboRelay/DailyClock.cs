namespace RoboRelay;

// Only a live tick crossing the scheduled instant can dispatch a run.
public sealed class DailyClock(DateTime start)
{
    private DateTime previous = start;
    private bool suspended;

    public void PowerChanged(bool sleeping, DateTime now)
    {
        suspended = sleeping;
        previous = now;
    }

    public IReadOnlyList<SyncJob> Tick(DateTime now, IEnumerable<SyncJob> jobs)
    {
        var from = previous;
        previous = now;
        if (suspended || now <= from || now - from > TimeSpan.FromSeconds(4)) return [];
        var day = DateOnly.FromDateTime(now);
        return jobs.Where(j => j.Daily && day.ToDateTime(j.Time) > from &&
            day.ToDateTime(j.Time) <= now).ToList();
    }

    public static DateTime Next(SyncJob job, DateTime now, bool ranToday)
    {
        var due = DateOnly.FromDateTime(now).ToDateTime(job.Time);
        return due > now && !ranToday ? due : due.AddDays(1);
    }
}
