using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

namespace RoboRelay;

public partial class MainWindow : ArcWindow
{
    private readonly Store store;
    private readonly CopyEngine engine;
    private readonly List<SyncJob> jobs;
    private readonly DailyClock clock = new(DateTime.Now);
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private JobEditor editor = null!;
    private bool dirty, history, restoring, closingApproved, dialogOpen;
    private RunRecord? outputRun;
    private bool outputReading, outputSettled;
    private readonly List<(RunRecord Run, Control Row)> historyRows = [];

    public MainWindow() : this(App.Storage) { }

    internal MainWindow(Store store)
    {
        this.store = store;
        engine = new CopyEngine(store);
        jobs = store.LoadJobs();
        InitializeComponent();
        LoadEditor(jobs.FirstOrDefault() ?? new SyncJob());
        Opened += (_, _) =>
        {
            Win32Properties.AddWndProcHookCallback(this, OnPowerMessage);
            restoring = true;
            try
            {
                Awake.IsChecked = store.Settings.KeepAwake;
                WindowsSystem.KeepAwake(Awake.IsChecked == true);
            }
            catch (Exception e) { Awake.IsChecked = false; Status.Text = e.Message; }
            finally { restoring = false; }
            clock.PowerChanged(false, DateTime.Now);
            timer.Start();
        };
        timer.Tick += Tick;
        Closing += HandleClosing;
        Closed += (_, _) => { timer.Stop(); outputRun = null; WindowsSystem.KeepAwake(false); };
    }

    private IntPtr OnPowerMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const uint wmPowerBroadcast = 0x218;
        if (msg == wmPowerBroadcast && (int)wParam is 4 or 7 or 18)
            clock.PowerChanged((int)wParam == 4, DateTime.Now);
        return IntPtr.Zero;
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        foreach (var (job, slot, due) in clock.Tick(now, jobs))
        {
            if (!engine.IsRunning(job.Id) && !store.HasDaily(job.Id, due))
                _ = Execute(job, false, true, Store.DailyKey(due), slot.MaxRunMinutes);
        }
        UpdateSchedule();
        if (StopButton.IsVisible) StopButton.IsEnabled = engine.CanStop(editor.Original.Id);
        _ = RefreshOutput();
    }

    private void LoadEditor(SyncJob job)
    {
        if (editor != null) editor.PropertyChanged -= EditorChanged;
        editor = new(job);
        DataContext = editor;
        editor.PropertyChanged += EditorChanged;
        dirty = false;
        Dry.IsChecked = false;
        ScheduleOptions.IsExpanded = CopyOptions.IsExpanded = FilterOptions.IsExpanded = false;
        history = false;
        outputRun = null;
        Heading.Text = job.Name.Length == 0 ? "新建同步任务" : job.Name;
        Status.Text = "";
        RefreshSidebar();
        Present();
    }

    private void EditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(JobEditor.CopyOptionsSummary) or nameof(JobEditor.FilterOptionsSummary)) return;
        dirty = true;
        Preview();
    }

    private async Task<bool> MayDiscard() => !dirty || await Confirm(
        "放弃未保存的修改？", "切换任务后，当前表单中的修改将丢失。", "放弃修改");

    private async Task<bool> Confirm(string title, string detail, string action, bool isDanger = false)
    {
        dialogOpen = true;
        try
        {
            return await Dialog.ConfirmAsync(this, title, detail, action, "取消", isDanger);
        }
        finally { dialogOpen = false; }
    }

    private void RefreshSidebar()
    {
        CountLabel.Text = $"同步任务  ·  {jobs.Count}";
        JobList.Children.Clear();
        if (jobs.Count == 0) JobList.Children.Add(new TextBlock { Text = "尚无已保存的任务", Classes = { "note" }, Margin = new Thickness(4) });
        foreach (var job in jobs.OrderBy(j => j.Name))
        {
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = job.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = engine.IsRunning(job.Id) ? "执行中" :
                job.Daily && job.Slots.Length > 0 ? (job.Slots.Length == 1 ? $"每日  {job.Slots[0].Time:HH:mm}" : $"每日 {job.Slots.Length} 次") : "手动执行", Classes = { "note" } });
            var item = new ArcButton { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, Height = 56,
                Variant = job.Id == editor.Original.Id ? ButtonVariant.Secondary : ButtonVariant.Ghost };
            item.Click += async (_, _) => { if (job.Id != editor.Original.Id && await MayDiscard()) LoadEditor(job); };
            JobList.Children.Add(item);
        }
    }

    private void UpdateSchedule()
    {
        var job = jobs.Find(j => j.Id == editor.Original.Id);
        if (job?.Daily != true) { ScheduleLabel.Text = "单向复制  ·  手动执行"; return; }
        var now = DateTime.Now;
        var next = DailyClock.Next(job, now, due => store.HasDaily(job.Id, due));
        ScheduleLabel.Text = next.HasValue ? $"单向复制  ·  下次执行 {next:MM-dd HH:mm}" : "尚未设置每日执行时间";
    }

    private void Present()
    {
        var editing = !history && outputRun == null;
        EditorScroll.IsVisible = PreviewHeader.IsVisible = PreviewPanel.IsVisible = editing;
        HistoryScroll.IsVisible = history;
        HistoryButton.Content = history ? "返回任务" : "执行历史";
        OutputPanel.IsVisible = outputRun != null;
        LiveButton.IsVisible = outputRun != null || engine.IsRunning(editor.Original.Id);
        LiveButton.Content = outputRun != null ? "返回任务" : "查看实时输出";
        var id = editor.Original.Id;
        var running = engine.IsRunning(id);
        SaveButton.IsVisible = editing;
        RunButton.IsVisible = editing && !running;
        StopButton.IsVisible = running;
        StopButton.IsEnabled = engine.CanStop(id);
        DeleteButton.IsVisible = editing && jobs.Any(j => j.Id == editor.Original.Id);
        UpdateSchedule();
        if (history) FillHistory();
        Preview();
    }

    private void LiveClick(object? sender, RoutedEventArgs e)
    {
        if (outputRun != null)
        {
            outputRun = null;
            Present();
            return;
        }

        var id = editor.Original.Id;
        if (engine.ActiveRunKey(id) is not { } key) { Present(); return; }
        try
        {
            outputRun = store.ReadRun(id, key);
            outputSettled = false;
            history = false;
            OutputText.Text = "";
            OutputLimit.IsVisible = false;
            OutputStatus.Text = $"{outputRun.Mode} · {outputRun.Result}";
            OutputScroll.Offset = default;
            Present();
            _ = RefreshOutput();
        }
        catch (Exception e1) when (e1 is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"无法读取执行记录。{e1.Message}";
        }
    }

    private async Task RefreshOutput()
    {
        if (outputRun is not { } observed || outputReading || outputSettled) return;
        outputReading = true;
        try
        {
            var run = store.ReadRun(observed.JobId, observed.Key);
            (string Text, bool Trimmed) tail;
            try { tail = await Store.ReadLogTail(store.Log(run.JobId, run.Key)); }
            catch (FileNotFoundException) { tail = ("", false); }
            if (!ReferenceEquals(outputRun, observed)) return;

            var elapsed = (run.Ended ?? DateTimeOffset.Now) - run.Started;
            var seconds = Math.Max(0L, (long)elapsed.TotalSeconds);
            OutputStatus.Text = $"{run.Mode} · {run.Result} · {TimeSpan.FromSeconds(seconds):c}"
                + (run.Detail.Length == 0 ? "" : $" · {run.Detail}");
            OutputLimit.IsVisible = tail.Trimmed;
            OutputLimit.Text = run.Ended == null ? "正在显示日志末尾，完整日志可在执行结束后查看。"
                : "正在显示日志末尾，可在执行历史中查看完整日志。";
            var content = tail.Text.Length != 0 ? tail.Text : run.Ended == null
                ? "等待 Robocopy 输出…" : "本次执行没有 Robocopy 日志输出。";
            if (content != OutputText.Text)
            {
                var following = OutputScroll.Extent.Height - OutputScroll.Viewport.Height - OutputScroll.Offset.Y <= 12;
                OutputText.Text = content;
                if (following)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(outputRun, observed)) OutputScroll.ScrollToEnd();
                    }, DispatcherPriority.Loaded);
            }
            outputSettled = run.Ended != null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(outputRun, observed)) OutputStatus.Text = $"暂时无法读取实时输出。{e.Message}";
        }
        finally { outputReading = false; }
    }

    private void Preview()
    {
        if (editor == null) return;
        var dry = Dry.IsChecked == true;
        var busy = engine.IsRunning(editor.Original.Id);
        DeleteButton.IsEnabled = !busy;
        try
        {
            var job = editor.Value();
            PreviewText.Text = CopyCommand.Display(CopyCommand.Build(job, dry, null));
            CopyPreview.Value = PreviewText.Text;
            CopyPreview.IsEnabled = true;
            SaveButton.IsEnabled = RunButton.IsEnabled = !busy;
        }
        catch (ArgumentException e)
        {
            PreviewText.Text = e.Message;
            CopyPreview.IsEnabled = SaveButton.IsEnabled = RunButton.IsEnabled = false;
        }
        RunButton.Content = busy ? "执行中…" : (dirty ? "保存并" : "") + (dry ? "试运行" : "执行同步");
    }

    private void FillHistory()
    {
        var runs = store.Runs(editor.Original.Id).ToList();
        if (HistoryList.Children.Count > 0 && runs.SequenceEqual(historyRows.Select(row => row.Run))) return;

        var existing = historyRows.ToDictionary(row => row.Run, row => row.Row);
        historyRows.Clear();
        foreach (var run in runs)
            historyRows.Add((run, existing.TryGetValue(run, out var row) ? row : BuildHistoryRow(run)));
        HistoryList.Children.Clear();
        foreach (var (_, row) in historyRows) HistoryList.Children.Add(row);
        if (HistoryList.Children.Count == 0) HistoryList.Children.Add(new TextBlock { Text = "此任务还没有执行记录。", Classes = { "note" } });
    }

    private Control BuildHistoryRow(RunRecord run)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = $"{run.Started.LocalDateTime:yyyy-MM-dd  HH:mm:ss}     {run.Mode} · {run.Result}",
            FontWeight = FontWeight.SemiBold });
        var code = run.ExitCode is int c ? $"返回码 {c}   " : "";
        var limit = run.MaxRunMinutes switch { null => "", 0 => "不限时", var minutes => $"时限 {minutes} 分钟" };
        var elapsed = run.Ended is { } end ? $"耗时 {(end - run.Started).TotalSeconds:0.#} 秒" : "";
        panel.Children.Add(new TextBlock { Text = $"{code}{elapsed}   {limit}   {run.Notification}".Trim(), Classes = { "note" } });
        if (run.Detail.Length > 0) panel.Children.Add(new TextBlock { Text = run.Detail, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new SelectableTextBlock { Text = run.Command, Classes = { "note" }, TextWrapping = TextWrapping.Wrap });
        var log = store.Log(run.JobId, run.Key);
        if (run.Ended != null && File.Exists(log))
            panel.Children.Add(RunLogView.Create(log));
        return panel;
    }

    private SyncJob SaveForm()
    {
        var job = editor.Value();
        store.Save(job);
        jobs.RemoveAll(existing => existing.Id == job.Id);
        jobs.Add(job);
        dirty = false;
        Heading.Text = job.Name;
        RefreshSidebar();
        Present();
        return job;
    }

    private async Task Execute(SyncJob job, bool dry, bool scheduled, string key, int maxRunMinutes)
    {
        try
        {
            var pending = engine.Run(job, dry, scheduled, key, maxRunMinutes);
            Status.Text = $"{job.Name} · {(dry ? "试运行" : "同步")}执行中…";
            RefreshSidebar();
            Present();
            var result = await pending;
            Status.Text = $"{job.Name} · {result.Mode}{result.Result}  {result.Detail}  {result.Notification}";
        }
        catch (Exception e) { Status.Text = e.Message; }
        finally { RefreshSidebar(); Present(); }
    }

    private void SaveClick(object? sender, RoutedEventArgs e)
    {
        try { SaveForm(); Status.Text = "任务已保存"; }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private async void RunClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dry = Dry.IsChecked == true;
            var form = editor.Value();
            var minutes = new NumberField { Label = "本次最大执行时间（分钟，0 为不限）",
                Minimum = 0, Maximum = SyncJob.MaxRunMinutesLimit, Value = form.MaxRunMinutes };
            object? result;
            dialogOpen = true;
            try
            {
                result = await Dialog.ShowAsync(this, dry ? "试运行" : "手动同步", minutes, "仅对本次执行生效。",
                    new DialogAction("取消", false, ButtonVariant.Secondary),
                    new DialogAction(dry ? "开始试运行" : "开始同步", true, ButtonVariant.Primary));
            }
            finally { dialogOpen = false; }
            if (result is not true) return;
            var limit = SyncJob.ValidateMinutes(minutes.Value);
            if (engine.IsRunning(form.Id)) { Status.Text = "该任务正在执行。"; return; }
            var job = SaveForm();
            await Execute(job, dry, false, CopyEngine.ManualKey(), limit);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void AddSlotClick(object? sender, RoutedEventArgs e) =>
        editor.Slots.Add(new SlotEditor("", editor.MaxRunMinutes));

    private void RemoveSlotClick(object? sender, RoutedEventArgs e)
    {
        if (sender is ArcButton { DataContext: SlotEditor slot }) editor.Slots.Remove(slot);
    }

    private void StopClick(object? sender, RoutedEventArgs e)
    {
        var id = editor.Original.Id;
        if (engine.TryStop(id) && engine.IsRunning(id)) Status.Text = "已请求停止，正在等待 Robocopy 退出…";
        StopButton.IsEnabled = false;
    }

    private async void NewClick(object? sender, RoutedEventArgs e) { if (await MayDiscard()) LoadEditor(new SyncJob()); }
    private void HistoryClick(object? sender, RoutedEventArgs e)
    {
        outputRun = null;
        history = !history;
        Present();
    }
    private void DryChanged(object? sender, RoutedEventArgs e) => Preview();

    private async Task Pick(bool source)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = source ? "选择源目录" : "选择目标目录" });
            if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
            if (source) editor.Source = path; else editor.Destination = path;
        }
        catch (Exception e) { Status.Text = e.Message; }
    }

    private async void SourceClick(object? sender, RoutedEventArgs e) => await Pick(true);
    private async void DestinationClick(object? sender, RoutedEventArgs e) => await Pick(false);
    private async void DeleteClick(object? sender, RoutedEventArgs e)
    {
        var id = editor.Original.Id;
        if (!await Confirm("删除同步任务？", "移除这个任务及其每日调度。已复制的文件和磁盘上的历史记录会保留。", "删除任务", isDanger: true)) return;
        if (engine.IsRunning(id)) { Status.Text = "请等待任务执行完毕。"; return; }
        try { store.Delete(id); jobs.RemoveAll(j => j.Id == id); LoadEditor(jobs.FirstOrDefault() ?? new SyncJob()); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void AwakeChanged(object? sender, RoutedEventArgs e)
    {
        if (restoring || !IsVisible) return;
        var enabled = Awake.IsChecked == true;
        try
        {
            WindowsSystem.KeepAwake(enabled);
            store.SaveSettings(store.Settings with { KeepAwake = enabled });
            Status.Text = enabled ? "已请求 Windows 保持系统唤醒，屏幕仍可关闭。" : "已恢复系统默认睡眠策略。";
        }
        catch (Exception ex)
        {
            restoring = true;
            try { Awake.IsChecked = !enabled; WindowsSystem.KeepAwake(!enabled); }
            finally { restoring = false; Status.Text = ex.Message; }
        }
    }

    private async void SettingsClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var settings = new SettingsView(store);
            var dialog = new Dialog { Title = "设置与更新", CloseButtonName = "关闭设置", Size = ControlSize.Large, Content = settings };
            dialog.Closing += (_, args) => args.Cancel = settings.IsDownloading;
            settings.InstallerReady += path => dialog.Close(path);
            object? result;
            dialogOpen = true;
            try { result = await dialog.ShowAsync(this); }
            finally { dialogOpen = false; }
            if (result is not string installer) return;
            if (engine.Busy) { Status.Text = "任务仍在执行，请结束后安装更新。"; return; }
            if (!await MayDiscard() || engine.Busy) return;
            Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true });
            closingApproved = true;
            Close();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private async void HandleClosing(object? sender, WindowClosingEventArgs e)
    {
        if (closingApproved) return;
        if (dialogOpen) { e.Cancel = true; return; }
        if (engine.Busy) { e.Cancel = true; Status.Text = "任务正在执行，可以最小化窗口，完成后即可退出。"; return; }
        if (!dirty) return;
        e.Cancel = true;
        if (await Confirm("放弃修改并退出？", "当前任务有尚未保存的修改。", "退出程序") && !engine.Busy)
        { closingApproved = true; Close(); }
    }
}
