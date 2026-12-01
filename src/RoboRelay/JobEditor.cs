using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace RoboRelay;

public sealed partial class SlotEditor(string time, decimal maxRunMinutes) : ObservableObject
{
    [ObservableProperty] private string timeText = time;
    [ObservableProperty] private decimal minutes = maxRunMinutes;
}

public sealed partial class JobEditor : ObservableObject
{
    public SyncJob Original { get; }
    [ObservableProperty] private string name;
    [ObservableProperty] private string source;
    [ObservableProperty] private string destination;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private bool emptyDirectories;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private bool restartable;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private bool skipOlder;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private bool fatTimes;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private decimal threads;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private decimal retries;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private decimal waitSeconds;
    [ObservableProperty] private decimal maxRunMinutes;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private string excludeFiles;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private string excludeDirs;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private string additionalArguments;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private bool noFileList;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private bool noDirectoryList;
    [ObservableProperty] private bool daily;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private bool notifySuccess;

    public ObservableCollection<SlotEditor> Slots { get; }

    public string ScheduleSummary => !Daily ? "已关闭" : Slots.Count == 0 ? "请添加执行时间" :
        string.Join(" · ", Slots.Select(slot => $"{slot.TimeText}（{(slot.Minutes == 0 ? "不限时" : $"{slot.Minutes} 分钟")}）"));

    partial void OnDailyChanged(bool value) => OnPropertyChanged(nameof(ScheduleSummary));

    public JobEditor(SyncJob job)
    {
        Original = job;
        name = job.Name;
        source = job.Source;
        destination = job.Destination;
        emptyDirectories = job.EmptyDirectories;
        restartable = job.Restartable;
        skipOlder = job.SkipOlder;
        fatTimes = job.FatTimes;
        threads = job.Threads;
        retries = job.Retries;
        waitSeconds = job.WaitSeconds;
        maxRunMinutes = job.MaxRunMinutes;
        excludeFiles = job.ExcludeFiles;
        excludeDirs = job.ExcludeDirs;
        additionalArguments = job.AdditionalArguments;
        noFileList = job.NoFileList;
        noDirectoryList = job.NoDirectoryList;
        daily = job.Daily;
        notifySuccess = job.NotifySuccess;
        Slots = new(job.Slots.OrderBy(slot => slot.Time)
            .Select(slot => new SlotEditor(slot.Time.ToString("HH:mm", CultureInfo.InvariantCulture), slot.MaxRunMinutes)));
        foreach (var slot in Slots) slot.PropertyChanged += SlotChanged;
        Slots.CollectionChanged += (_, change) =>
        {
            if (change.OldItems != null)
                foreach (SlotEditor slot in change.OldItems) slot.PropertyChanged -= SlotChanged;
            if (change.NewItems != null)
                foreach (SlotEditor slot in change.NewItems) slot.PropertyChanged += SlotChanged;
            OnPropertyChanged(nameof(ScheduleSummary));
        };
    }

    private void SlotChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) =>
        OnPropertyChanged(nameof(ScheduleSummary));

    public string CopyOptionsSummary => string.Join(" · ", new[]
    {
        $"{Threads} 线程",
        Retries == 0 ? "不重试" : $"重试 {Retries} 次 / 间隔 {WaitSeconds} 秒",
        EmptyDirectories ? "包含空目录" : "跳过空目录",
        Restartable ? "断点续传" : null,
        SkipOlder ? "跳过较旧源文件" : null,
        FatTimes ? "两秒时间精度" : null,
        string.IsNullOrWhiteSpace(AdditionalArguments) ? null : $"自定义 {AdditionalArguments.Trim()}"
    }.Where(part => part != null));

    public string FilterOptionsSummary => string.Join(" · ", new[]
    {
        string.IsNullOrWhiteSpace(ExcludeFiles) ? "无文件排除" : $"文件排除 {ExcludeFiles.Trim()}",
        string.IsNullOrWhiteSpace(ExcludeDirs) ? "无目录排除" : $"目录排除 {ExcludeDirs.Trim()}",
        NotifySuccess ? "成功通知已开启" : "成功通知已关闭",
        NoFileList ? "/NFL" : null,
        NoDirectoryList ? "/NDL" : null
    }.Where(part => part != null));

    public SyncJob Value()
    {
        var slots = new List<DailySlot>();
        foreach (var row in Slots)
        {
            if (!TimeOnly.TryParseExact(row.TimeText, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                throw new ArgumentException("每日执行时间请输入 24 小时制 HH:mm，例如 22:30。");
            if (slots.Any(slot => slot.Time == time))
                throw new ArgumentException($"每日执行时间 {row.TimeText} 重复。");
            slots.Add(new(time, SyncJob.ValidateMinutes(row.Minutes)));
        }
        if (Daily && slots.Count == 0) throw new ArgumentException("请至少添加一个每日执行时间。");
        return CopyCommand.Validate(Original with
        {
            Name = Name ?? "", Source = Source ?? "", Destination = Destination ?? "",
            EmptyDirectories = EmptyDirectories, Restartable = Restartable,
            SkipOlder = SkipOlder, FatTimes = FatTimes, Threads = (int)Threads, Retries = (int)Retries,
            WaitSeconds = (int)WaitSeconds, MaxRunMinutes = SyncJob.ValidateMinutes(MaxRunMinutes),
            ExcludeFiles = ExcludeFiles ?? "", ExcludeDirs = ExcludeDirs ?? "",
            AdditionalArguments = AdditionalArguments ?? "", NoFileList = NoFileList, NoDirectoryList = NoDirectoryList,
            Daily = Daily, Slots = slots.OrderBy(slot => slot.Time).ToArray(), NotifySuccess = NotifySuccess
        });
    }
}
