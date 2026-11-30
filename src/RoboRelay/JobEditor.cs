using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace RoboRelay;

public sealed partial class JobEditor(SyncJob job) : ObservableObject
{
    public SyncJob Original { get; } = job;
    [ObservableProperty] private string name = job.Name;
    [ObservableProperty] private string source = job.Source;
    [ObservableProperty] private string destination = job.Destination;
    [ObservableProperty] private bool emptyDirectories = job.EmptyDirectories;
    [ObservableProperty] private bool restartable = job.Restartable;
    [ObservableProperty] private bool skipOlder = job.SkipOlder;
    [ObservableProperty] private bool fatTimes = job.FatTimes;
    [ObservableProperty] private decimal threads = job.Threads;
    [ObservableProperty] private decimal retries = job.Retries;
    [ObservableProperty] private decimal waitSeconds = job.WaitSeconds;
    [ObservableProperty] private decimal maxRunMinutes = job.MaxRunMinutes;
    [ObservableProperty] private string excludeFiles = job.ExcludeFiles;
    [ObservableProperty] private string excludeDirs = job.ExcludeDirs;
    [ObservableProperty] private bool daily = job.Daily;
    [ObservableProperty] private string time = job.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
    [ObservableProperty] private bool notifySuccess = job.NotifySuccess;

    public SyncJob Value()
    {
        if (!TimeOnly.TryParseExact(Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            if (Daily) throw new ArgumentException("每日执行时间请输入 24 小时制 HH:mm，例如 22:30。");
            parsed = Original.Time;
        }
        return CopyCommand.Validate(Original with
        {
            Name = Name ?? "", Source = Source ?? "", Destination = Destination ?? "",
            EmptyDirectories = EmptyDirectories, Restartable = Restartable,
            SkipOlder = SkipOlder, FatTimes = FatTimes, Threads = (int)Threads, Retries = (int)Retries,
            WaitSeconds = (int)WaitSeconds, MaxRunMinutes = (int)MaxRunMinutes,
            ExcludeFiles = ExcludeFiles ?? "", ExcludeDirs = ExcludeDirs ?? "",
            Daily = Daily, Time = parsed, NotifySuccess = NotifySuccess
        });
    }
}
