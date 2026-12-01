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

    public IReadOnlyList<(SyncJob Job, DailySlot Slot, DateTime Due)> Tick(DateTime now, IEnumerable<SyncJob> jobs)
    {
        var previousTick = previous;
        previous = now;
        if (suspended || now <= previousTick || now - previousTick > TimeSpan.FromSeconds(4)) return [];
        var day = DateOnly.FromDateTime(now);
        return (from job in jobs
                where job.Daily
                from slot in job.Slots
                let due = day.ToDateTime(slot.Time)
                where due > previousTick && due <= now
                select (job, slot, due)).ToList();
    }

    public static DateTime? Next(SyncJob job, DateTime now, Func<DateTime, bool> alreadyRan)
    {
        if (!job.Daily || job.Slots.Length == 0) return null;
        var day = DateOnly.FromDateTime(now);
        var times = job.Slots.Select(slot => slot.Time).Order().ToArray();
        foreach (var time in times)
        {
            var due = day.ToDateTime(time);
            if (due > now && !alreadyRan(due)) return due;
        }
        return day.AddDays(1).ToDateTime(times[0]);
    }
}
