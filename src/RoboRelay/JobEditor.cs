using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace RoboRelay;

public sealed partial class JobEditor(SyncJob job) : ObservableObject
{
    public SyncJob Original { get; } = job;
    [ObservableProperty] private string name = job.Name;
    [ObservableProperty] private string source = job.Source;
    [ObservableProperty] private string destination = job.Destination;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private bool emptyDirectories = job.EmptyDirectories;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private bool restartable = job.Restartable;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private bool skipOlder = job.SkipOlder;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private bool fatTimes = job.FatTimes;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private decimal threads = job.Threads;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private decimal retries = job.Retries;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private decimal waitSeconds = job.WaitSeconds;
    [ObservableProperty] private decimal maxRunMinutes = job.MaxRunMinutes;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private string excludeFiles = job.ExcludeFiles;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private string excludeDirs = job.ExcludeDirs;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyOptionsSummary))] private string additionalArguments = job.AdditionalArguments;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private bool noFileList = job.NoFileList;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private bool noDirectoryList = job.NoDirectoryList;
    [ObservableProperty] private bool daily = job.Daily;
    [ObservableProperty] private string time = job.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterOptionsSummary))] private bool notifySuccess = job.NotifySuccess;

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
            AdditionalArguments = AdditionalArguments ?? "", NoFileList = NoFileList, NoDirectoryList = NoDirectoryList,
            Daily = Daily, Time = parsed, NotifySuccess = NotifySuccess
        });
    }
}
