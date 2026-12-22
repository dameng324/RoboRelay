using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace RoboRelay;

public partial class MainPage
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowSubclassProc(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam,
        UIntPtr subclassId, UIntPtr referenceData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hwnd, WindowSubclassProc callback, UIntPtr subclassId, UIntPtr referenceData);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private IntPtr smallIconHandle;
    private IntPtr largeIconHandle;

    private static readonly WindowSubclassProc PowerMessageHandler = HandlePowerMessage;
    private static readonly UIntPtr PowerSubclassId = new(1);

    private readonly Store store;
    private readonly CopyEngine engine;
    private readonly List<SyncJob> jobs;
    private readonly Dictionary<Guid, RunRecord?> latestRuns = [];
    private readonly Dictionary<Guid, int> runCounts = [];
    private readonly DailyClock clock = new(DateTime.Now);
    private readonly Timer timer;
    private readonly Stack<long> _logPrevious = [];
    private readonly ToastStore _toasts = new();
    private JobEditor editor = null!;
    private Window? window;
    private bool dirty, closingApproved, disposed;
    private bool outputReading, outputSettled, settingsDownloading;
    private bool _logLoading;
    private long _logCurrentOffset;
    private int _logLoadGeneration;
    private string _runningSignature = "";
    private IntPtr powerHwnd;
    private GCHandle powerTarget;
    private ReleasePackage? availableUpdate;
    private Func<Task>? confirmAction;
    private Func<Task>? discardAction;
    private bool confirmIsDiscard;
    private string? _logPath;
    private IReadOnlyList<RunRecord> _historyRuns = [];

    private readonly State<int> _revision = new(0);
    private readonly State<bool> _dark = new(false);
    private readonly State<string> _search = new("");
    private readonly State<string> _view = new("edit");
    private readonly State<string> _activeTab = new("schedule");
    private readonly State<string> _historyFilter = new("all");
    private readonly State<string> _heading = new("新建同步任务");
    private readonly State<string> _schedule = new("单向复制 · 手动执行");
    private readonly State<string> _status = new("");
    private readonly State<string> _preview = new("");
    private readonly State<bool> _canPreview = new(false);
    private readonly State<bool> _busy = new(false);
    private readonly State<bool> _canStop = new(false);
    private readonly State<bool> _dry = new(false);
    private readonly State<bool> _awake = new(false);
    private readonly State<bool> _autoStart = new(false);
    private readonly State<bool> _isMaximized = new(false);
    private readonly State<string> _modal = new("");
    private readonly State<string> _modalTitle = new("");
    private readonly State<string> _modalMessage = new("");
    private readonly State<string> _modalAction = new("");
    private readonly State<bool> _modalDanger = new(false);
    private readonly State<decimal> _runMinutes = new(0);
    private readonly State<string> _barkEndpoint = new("");
    private readonly State<string> _settingsFeedback = new("");
    private readonly State<string> _updateFeedback = new("");
    private readonly State<string> _updateButton = new("检查更新");
    private readonly State<bool> _settingsBusy = new(false);
    private readonly State<string> _outputStatus = new("");
    private readonly State<string> _outputLimit = new("");
    private readonly State<string> _outputText = new("");
    private readonly State<string> _logText = new("");
    private readonly State<bool> _logHasFile = new(false);
    private readonly State<long?> _logNext = new((long?)null);
    private readonly State<RunRecord?> _outputRun = new((RunRecord?)null);
    private readonly State<RunRecord?> _selectedLog = new((RunRecord?)null);

    private string ShellClass => _dark.Value ? "app-shell is-dark" : "app-shell";
    private bool ShowCustomWindowControls => true;
    private string MaxIconClass => _isMaximized.Value ? "max-icon is-max" : "max-icon";

    public MainPage(Store store)
    {
        this.store = store;
        engine = new CopyEngine(store);
        jobs = store.LoadJobs();
        _dark.Value = store.Settings.DarkMode;
        try { _autoStart.Value = WindowsSystem.IsAutoStartEnabled(); }
        catch (Exception) { _autoStart.Value = false; }
        RefreshAllRunCaches();
        LoadEditor(jobs.FirstOrDefault(j => j.Daily) ?? jobs.FirstOrDefault() ?? new SyncJob());
        try
        {
            _awake.Value = store.Settings.KeepAwake;
            WindowsSystem.KeepAwake(_awake.Value);
        }
        catch (Exception e)
        {
            _awake.Value = false;
            _status.Value = e.Message;
        }

        try { _barkEndpoint.Value = Bark.Reveal(store.Settings.ProtectedBarkUrl); }
        catch (Exception) { _settingsFeedback.Value = "无法解密已保存的设备地址，请重新输入。"; }

        timer = new Timer(_ =>
        {
            if (__NeedsStateMarshal(out var dispatcher) && dispatcher is not null) dispatcher.Post(Tick);
            else Tick();
        }, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void AttachWindow(Window target)
    {
        window = target;
        target.MinWidth = 860;
        target.MinHeight = 620;
        target.NonClientHitTest = point =>
        {
            if (point.Y < 38 && point.X < target.ClientSize.Width - 186)
                return WindowHitTestKind.Caption;
            return WindowHitTestKind.Client;
        };
        ApplyTheme();
        target.Opened += _ =>
        {
            ApplyTheme();
            ApplyTaskbarIcon(target);
            _isMaximized.Value = target.IsMaximized;
            clock.PowerChanged(false, DateTime.Now);
            timer.Change(500, 500);
            AttachPowerMessageHook(target);
        };
        target.ClosingRequested += WindowClosing;
        target.Closed += _ => Dispose();
    }

    private void ApplyTheme()
    {
        if (window is not null)
            window.Theme = _dark.Value ? WindowTheme.Dark : WindowTheme.Light;
        if (Root is { } root)
            ShadcnTheme.Apply(root, _dark.Value, ShadcnBaseColor.Slate, ShadcnAccentColor.Blue, ShadcnRadius.Default);
    }

    private void ApplyTaskbarIcon(Window target)
    {
        if (target.TryGetPlatformHandle() is not { IsValid: true } handle) return;
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return;
        var large = new IntPtr[1];
        var small = new IntPtr[1];
        var count = ExtractIconExW(exe, 0, large, small, 1);
        if (count == 0) return;
        const uint wmSetIcon = 0x0080;
        if (large[0] != IntPtr.Zero)
        {
            largeIconHandle = large[0];
            SendMessageW(handle.Handle, wmSetIcon, (UIntPtr)1, largeIconHandle);
        }
        if (small[0] != IntPtr.Zero)
        {
            smallIconHandle = small[0];
            SendMessageW(handle.Handle, wmSetIcon, (UIntPtr)0, smallIconHandle);
        }
    }

    private void TitleBarPointerDown(PointerEvent e)
    {
        if (window is not null && e.Button == PointerButtons.Left && e.Position.X < window.ClientSize.Width - 186)
            window.BeginDragMove();
    }

    private void MinimizeClick() => window?.Minimize();

    private void ToggleMaximizeClick()
    {
        if (window is null) return;
        window.ToggleMaximize();
        _isMaximized.Value = window.IsMaximized;
        _revision.Value++;
    }

    private void CloseClick() => window?.Close();

    private void ToggleTheme() => SetDarkMode(!_dark.Value);

    private void SetDarkMode(bool value)
    {
        _dark.Value = value;
        try { store.SaveSettings(store.Settings with { DarkMode = value }); }
        catch (Exception) { /* theme still toggles for current session */ }
        ApplyTheme();
        _revision.Value++;
    }

    private void AttachPowerMessageHook(Window target)
    {
        if (target.TryGetPlatformHandle() is not { IsValid: true } handle) return;
        powerTarget = GCHandle.Alloc(this);
        powerHwnd = handle.Handle;
        var referenceData = new UIntPtr(unchecked((ulong)GCHandle.ToIntPtr(powerTarget).ToInt64()));
        if (SetWindowSubclass(powerHwnd, PowerMessageHandler, PowerSubclassId, referenceData)) return;
        powerTarget.Free();
        powerHwnd = IntPtr.Zero;
        _status.Value = $"无法监听 Windows 睡眠事件。{new Win32Exception(Marshal.GetLastWin32Error()).Message}";
    }

    private static IntPtr HandlePowerMessage(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam,
        UIntPtr subclassId, UIntPtr referenceData)
    {
        if (message == 0x218)
        {
            var reason = unchecked((uint)wParam.ToUInt64());
            var pointer = new IntPtr(unchecked((long)referenceData.ToUInt64()));
            if (reason is 4 or 7 or 18 && GCHandle.FromIntPtr(pointer).Target is MainPage page)
                page.clock.PowerChanged(reason == 4, DateTime.Now);
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Dispose();
        if (powerTarget.IsAllocated) powerTarget.Free();
        if (smallIconHandle != IntPtr.Zero) { DestroyIcon(smallIconHandle); smallIconHandle = IntPtr.Zero; }
        if (largeIconHandle != IntPtr.Zero) { DestroyIcon(largeIconHandle); largeIconHandle = IntPtr.Zero; }
        WindowsSystem.KeepAwake(false);
    }

    private void RefreshAllRunCaches()
    {
        latestRuns.Clear();
        runCounts.Clear();
        foreach (var job in jobs) RefreshRunCache(job.Id);
    }

    private void RefreshRunCache(Guid jobId)
    {
        try
        {
            var list = store.Runs(jobId).ToList();
            runCounts[jobId] = list.Count;
            latestRuns[jobId] = list.FirstOrDefault();
        }
        catch (Exception)
        {
            runCounts[jobId] = 0;
            latestRuns[jobId] = null;
        }
    }

    private RunRecord? GetLatestRun(Guid jobId) => latestRuns.GetValueOrDefault(jobId);
    private int JobHistoryCount(Guid jobId) => runCounts.GetValueOrDefault(jobId);
    private bool IsSavedJob(Guid jobId) => jobs.Any(j => j.Id == jobId);

    private List<SyncJob> FilteredJobs()
    {
        var query = _search.Value.Trim();
        var ordered = jobs.OrderBy(j => j.Name);
        if (query.Length == 0) return ordered.ToList();
        return ordered.Where(j =>
            j.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || j.Source.Contains(query, StringComparison.OrdinalIgnoreCase)
            || j.Destination.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private string JobClass(SyncJob job) =>
        job.Id == editor.Original.Id ? "job-item-card selected" : "job-item-card";

    private string JobDotClass(SyncJob job)
    {
        if (engine.IsRunning(job.Id)) return "job-dot dot-info";
        return GetLatestRun(job.Id)?.Result switch
        {
            "成功" => "job-dot dot-success",
            "失败" => "job-dot dot-danger",
            "超时" => "job-dot dot-warning",
            "执行中" => "job-dot dot-info",
            _ => "job-dot dot-idle"
        };
    }

    private string? JobStatusBadge(SyncJob job)
    {
        if (engine.IsRunning(job.Id)) return "执行中";
        return GetLatestRun(job.Id)?.Result switch
        {
            "失败" => "失败",
            "超时" => "超时",
            _ => null
        };
    }

    private string JobBadgeClass(SyncJob job)
    {
        if (engine.IsRunning(job.Id)) return "job-badge info";
        return GetLatestRun(job.Id)?.Result switch
        {
            "失败" => "job-badge danger",
            "超时" => "job-badge warning",
            "成功" => "job-badge success",
            _ => "job-badge"
        };
    }

    private string JobSubtitle(SyncJob job) => engine.IsRunning(job.Id) ? "正在同步…" :
        job.Daily && job.Slots.Length > 0
            ? job.Slots.Length == 1 ? $"每日 {job.Slots[0].Time:HH:mm}" : $"每日 {job.Slots.Length} 次"
            : "手动执行";

    private string? JobLastRunText(SyncJob job)
    {
        if (engine.IsRunning(job.Id)) return null;
        if (GetLatestRun(job.Id) is not { } run) return null;
        return run.Started.LocalDateTime.ToString("MM-dd HH:mm");
    }

    private string SchedulePillClass()
    {
        var job = jobs.Find(j => j.Id == editor.Original.Id);
        return job?.Daily == true ? "pill pill-info" : "pill pill-muted";
    }

    private string ResultPillClass(string result) => result switch
    {
        "成功" => "pill pill-success",
        "失败" => "pill pill-danger",
        "超时" => "pill pill-warning",
        "执行中" => "pill pill-info",
        _ => "pill pill-muted"
    };

    private string PreviewBoxClass() =>
        _canPreview.Value || _busy.Value ? "command-preview" : "command-preview preview-error";

    private string StatusClass()
    {
        var text = _status.Value;
        if (text.Contains("失败") || text.Contains("错误") || text.Contains("超时") || text.Contains("无法") || text.Contains("请输入"))
            return "status-text error";
        if (text.Contains("执行中") || text.Contains("等待"))
            return "status-text running";
        if (text.Contains("成功") || text.Contains("已保存") || text.Contains("已复制"))
            return "status-text ok";
        return "status-text";
    }

    private static string CompactPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "未设置";
        return path.Length <= 34 ? path : "…" + path[^33..];
    }

    private string StatScheduleValue()
    {
        var job = jobs.Find(j => j.Id == editor.Original.Id);
        if (job?.Daily != true) return "手动触发";
        var next = DailyClock.Next(job, DateTime.Now, due => store.HasDaily(job.Id, due));
        return next.HasValue ? next.Value.ToString("MM-dd HH:mm") : "未设时间";
    }

    private string StatScheduleHint()
    {
        var job = jobs.Find(j => j.Id == editor.Original.Id);
        if (job?.Daily != true) return "随时在底部点击执行或试运行";
        return job.Slots.Length == 1 ? "每日定时执行 1 次" : $"每日定时执行 {job.Slots.Length} 次";
    }

    private string StatLatestHint()
    {
        if (GetLatestRun(editor.Original.Id) is not { } run) return "还没有运行过此任务";
        var time = run.Started.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
        return run.Detail.Length > 0 ? $"{time} · {run.Detail}" : time;
    }

    private int HistoryCount(string result) => _historyRuns.Count(r => r.Result == result);
    private int FailedHistoryCount() => _historyRuns.Count(r => r.Result is "失败" or "超时" or "中断");
    private int DryHistoryCount() => _historyRuns.Count(r => r.Mode == "试运行");

    private List<RunRecord> FilteredHistory() => _historyFilter.Value switch
    {
        "success" => _historyRuns.Where(r => r.Result == "成功").ToList(),
        "failed" => _historyRuns.Where(r => r.Result is "失败" or "超时" or "中断").ToList(),
        "dry" => _historyRuns.Where(r => r.Mode == "试运行").ToList(),
        _ => _historyRuns.ToList()
    };

    private string HistorySummary(RunRecord run)
    {
        var parts = new List<string>();
        if (run.ExitCode is int c) parts.Add($"返回码 {c}");
        if (run.Ended is { } end) parts.Add($"耗时 {(end - run.Started).TotalSeconds:0.#} 秒");
        if (run.MaxRunMinutes is int m) parts.Add(m == 0 ? "不限时" : $"时限 {m} 分钟");
        if (run.Notification.Length > 0) parts.Add(run.Notification);
        return string.Join(" · ", parts);
    }

    private void Tick()
    {
        if (disposed) return;
        var now = DateTime.Now;
        foreach (var (job, slot, due) in clock.Tick(now, jobs))
        {
            if (!engine.IsRunning(job.Id) && !store.HasDaily(job.Id, due))
                _ = Execute(job, false, true, Store.DailyKey(due), slot.MaxRunMinutes);
        }

        UpdateSchedule();
        _busy.Value = engine.IsRunning(editor.Original.Id);
        _canStop.Value = engine.CanStop(editor.Original.Id);
        if (window is not null && _isMaximized.Value != window.IsMaximized)
        {
            _isMaximized.Value = window.IsMaximized;
            _revision.Value++;
        }
        var runningSignature = string.Join(",", jobs.Where(job => engine.IsRunning(job.Id))
            .Select(job => job.Id).Order());
        if (runningSignature != _runningSignature)
        {
            _runningSignature = runningSignature;
            _revision.Value++;
        }
        if (_busy.Value || _outputRun.Value is not null) _ = RefreshOutput();
    }

    private void LoadEditor(SyncJob job)
    {
        if (editor is not null) editor.PropertyChanged -= EditorChanged;
        editor = new JobEditor(job);
        editor.PropertyChanged += EditorChanged;
        dirty = false;
        _dry.Value = false;
        _view.Value = "edit";
        _activeTab.Value = "schedule";
        _historyFilter.Value = "all";
        _outputRun.Value = null;
        _selectedLog.Value = null;
        _historyRuns = [];
        _heading.Value = job.Name.Length == 0 ? "新建同步任务" : job.Name;
        _status.Value = "";
        UpdateSchedule();
        Preview();
        _revision.Value++;
    }

    private void EditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(JobEditor.CopyOptionsSummary) or nameof(JobEditor.FilterOptionsSummary)) return;
        dirty = true;
        Preview();
        _revision.Value++;
    }

    private void UpdateSchedule()
    {
        var job = jobs.Find(j => j.Id == editor.Original.Id);
        if (job?.Daily != true)
        {
            _schedule.Value = "单向复制 · 手动执行";
            return;
        }
        var next = DailyClock.Next(job, DateTime.Now, due => store.HasDaily(job.Id, due));
        _schedule.Value = next.HasValue ? $"单向复制 · 下次执行 {next:MM-dd HH:mm}" : "尚未设置每日执行时间";
    }

    private void Preview()
    {
        if (editor is null) return;
        var busy = engine.IsRunning(editor.Original.Id);
        _busy.Value = busy;
        _canStop.Value = engine.CanStop(editor.Original.Id);
        try
        {
            var job = editor.Value();
            _preview.Value = CopyCommand.Display(CopyCommand.Build(job, _dry.Value, null));
            _canPreview.Value = !busy;
        }
        catch (ArgumentException e)
        {
            _preview.Value = e.Message;
            _canPreview.Value = false;
        }
    }

    private SyncJob SaveForm()
    {
        var job = editor.Value();
        store.Save(job);
        jobs.RemoveAll(existing => existing.Id == job.Id);
        jobs.Add(job);
        RefreshRunCache(job.Id);
        dirty = false;
        _heading.Value = job.Name;
        UpdateSchedule();
        Preview();
        _revision.Value++;
        return job;
    }

    private async Task Execute(SyncJob job, bool dry, bool scheduled, string key, int maxRunMinutes)
    {
        try
        {
            var pending = engine.Run(job, dry, scheduled, key, maxRunMinutes);
            _status.Value = $"{job.Name} · {(dry ? "试运行" : "同步")}执行中…";
            _toasts.Info("任务已启动", $"{job.Name}（{(dry ? "试运行 /L" : scheduled ? "每日执行" : "手动同步")}）");
            RefreshRunCache(job.Id);
            RefreshHistory(job.Id);
            _revision.Value++;
            var result = await pending;
            _status.Value = $"{job.Name} · {result.Mode}{result.Result}  {result.Detail}  {result.Notification}";
            if (result.Result == "成功")
                _toasts.Success($"{job.Name} · {result.Result}", result.Detail);
            else if (result.Result is "失败" or "超时")
                _toasts.Error($"{job.Name} · {result.Result}", result.Detail);
            else
                _toasts.Warning($"{job.Name} · {result.Result}", result.Detail);
        }
        catch (Exception e)
        {
            _status.Value = e.Message;
            _toasts.Error("执行失败", e.Message);
        }
        finally
        {
            RefreshRunCache(job.Id);
            RefreshHistory(job.Id);
            UpdateSchedule();
            Preview();
            _revision.Value++;
        }
    }

    private void RefreshHistory(Guid jobId)
    {
        if (_view.Value == "history" && editor.Original.Id == jobId)
            _historyRuns = store.Runs(jobId).ToList();
    }

    private void RequestConfirm(string title, string message, string action, bool danger, Func<Task> callback)
    {
        confirmAction = callback;
        confirmIsDiscard = false;
        _modalTitle.Value = title;
        _modalMessage.Value = message;
        _modalAction.Value = action;
        _modalDanger.Value = danger;
        _modal.Value = "confirm";
    }

    private void RequestDiscard(string title, string message, string action, Func<Task> callback)
    {
        if (!dirty)
        {
            _ = callback();
            return;
        }
        discardAction = callback;
        confirmIsDiscard = true;
        _modalTitle.Value = title;
        _modalMessage.Value = message;
        _modalAction.Value = action;
        _modalDanger.Value = false;
        _modal.Value = "confirm";
    }

    private void CancelModal()
    {
        _modal.Value = "";
        confirmAction = discardAction = null;
        confirmIsDiscard = false;
    }

    private void OnConfirmOpenChanged(bool open) { if (!open) CancelModal(); }
    private void OnRunOpenChanged(bool open) { if (!open) CancelModal(); }
    private void OnSettingsOpenChanged(bool open) { if (!open) CloseSettings(); }

    private async void ConfirmModal()
    {
        _modal.Value = "";
        var callback = confirmIsDiscard ? discardAction : confirmAction;
        confirmAction = discardAction = null;
        confirmIsDiscard = false;
        if (callback is not null) await callback();
        _revision.Value++;
    }

    private void WindowClosing(WindowClosingEventArgs args)
    {
        if (closingApproved) return;
        if (engine.Busy)
        {
            args.Cancel = true;
            _status.Value = "任务正在执行，可以最小化窗口，完成后即可退出。";
            _toasts.Warning("仍有任务运行中", "请等待当前同步完成或手动停止后再退出。");
            _revision.Value++;
            return;
        }
        if (!dirty) return;

        args.Cancel = true;
        RequestConfirm("放弃修改并退出？", "当前任务有尚未保存的修改。", "退出程序", false, () =>
        {
            closingApproved = true;
            window?.Close();
            return Task.CompletedTask;
        });
    }

    private void NewClick() =>
        RequestDiscard("放弃未保存的修改？", "切换任务后，当前表单中的修改将丢失。", "放弃修改",
            () => { LoadEditor(new SyncJob()); return Task.CompletedTask; });

    private void SelectJob(SyncJob job)
    {
        if (job.Id == editor.Original.Id) return;
        RequestDiscard("放弃未保存的修改？", "切换任务后，当前表单中的修改将丢失。", "放弃修改",
            () => { LoadEditor(job); return Task.CompletedTask; });
    }

    private void ShowEditView()
    {
        _outputRun.Value = null;
        _selectedLog.Value = null;
        _view.Value = "edit";
        _revision.Value++;
    }

    private void ShowHistoryView()
    {
        _outputRun.Value = null;
        _historyRuns = store.Runs(editor.Original.Id).ToList();
        _view.Value = "history";
        EnsureHistorySelection();
        _revision.Value++;
    }

    private void SetView(string? value)
    {
        if (value is null || value == _view.Value) return;
        switch (value)
        {
            case "edit":
                ShowEditView();
                break;
            case "history":
                ShowHistoryView();
                break;
            case "live":
                LiveClick();
                break;
        }
    }

    private void EnsureHistorySelection()
    {
        var list = FilteredHistory();
        if (list.Count == 0)
        {
            CloseHistoryLog();
            return;
        }
        if (_selectedLog.Value is { } current && list.Any(r => r.Key == current.Key))
            return;
        SelectHistoryRun(list[0]);
    }

    private string HistoryItemClass(RunRecord run) =>
        _selectedLog.Value?.Key == run.Key ? "history-list-item selected" : "history-list-item";

    private void SelectHistoryRun(RunRecord run)
    {
        _selectedLog.Value = run;
        _logPrevious.Clear();
        _logCurrentOffset = 0;
        _logNext.Value = null;
        var path = store.Log(run.JobId, run.Key);
        if (run.Ended is not null && File.Exists(path))
        {
            _logPath = path;
            _logHasFile.Value = true;
            _logText.Value = "正在加载日志…";
            _ = LoadLogPage(0, false);
        }
        else
        {
            _logLoadGeneration++;
            _logLoading = false;
            _logPath = null;
            _logHasFile.Value = false;
            _logText.Value = run.Ended is null ? "任务正在执行中，可切换到「实时输出」查看。" : "本次执行没有生成 Robocopy 日志文件。";
        }
        _revision.Value++;
    }

    private async void CopyHistoryCommand(RunRecord run)
    {
        try
        {
            await Platform.Clipboard.SetTextAsync(run.Command);
            _toasts.Success("已复制命令", run.Started.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"));
        }
        catch (Exception e) { _toasts.Error("无法复制命令", e.Message); }
    }

    private async void CopyHistoryLog()
    {
        try
        {
            await Platform.Clipboard.SetTextAsync(_logText.Value);
            _toasts.Success("已复制本页日志", $"第 {_logPrevious.Count + 1} 页");
        }
        catch (Exception e) { _toasts.Error("无法复制日志", e.Message); }
    }

    private void LiveClick()
    {
        if (_view.Value == "live" && _outputRun.Value is not null)
        {
            ShowEditView();
            return;
        }

        var id = editor.Original.Id;
        if (engine.ActiveRunKey(id) is not { } key)
        {
            if (_outputRun.Value is not null) { _view.Value = "live"; _revision.Value++; }
            return;
        }
        try
        {
            var run = store.ReadRun(id, key);
            _outputRun.Value = run;
            _view.Value = "live";
            outputSettled = false;
            _outputText.Value = "";
            _outputLimit.Value = "";
            _outputStatus.Value = $"{run.Mode} · {run.Result}";
            _ = RefreshOutput();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _status.Value = $"无法读取执行记录。{e.Message}";
        }
        _revision.Value++;
    }

    private async Task RefreshOutput()
    {
        if (_outputRun.Value is not { } observed || outputReading || outputSettled) return;
        outputReading = true;
        try
        {
            var run = store.ReadRun(observed.JobId, observed.Key);
            (string Text, bool Trimmed) tail;
            try { tail = await Store.ReadLogTail(store.Log(run.JobId, run.Key)); }
            catch (FileNotFoundException) { tail = ("", false); }
            if (!ReferenceEquals(_outputRun.Value, observed)) return;

            var elapsed = (run.Ended ?? DateTimeOffset.Now) - run.Started;
            var seconds = Math.Max(0L, (long)elapsed.TotalSeconds);
            _outputStatus.Value = $"{run.Mode} · {run.Result} · {TimeSpan.FromSeconds(seconds):c}"
                + (run.Detail.Length == 0 ? "" : $" · {run.Detail}");
            _outputLimit.Value = tail.Trimmed
                ? run.Ended == null ? "正在显示日志末尾，完整日志可在执行结束后查看。" : "正在显示日志末尾，可在执行历史中查看完整日志。"
                : "";
            _outputText.Value = tail.Text.Length != 0 ? tail.Text : run.Ended == null
                ? "等待 Robocopy 输出…" : "本次执行没有 Robocopy 日志输出。";
            outputSettled = run.Ended != null;
            _revision.Value++;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(_outputRun.Value, observed))
                _outputStatus.Value = $"暂时无法读取实时输出。{e.Message}";
        }
        finally { outputReading = false; }
    }

    private void OpenHistoryLog(RunRecord run) => SelectHistoryRun(run);

    private void CloseHistoryLog()
    {
        _logLoadGeneration++;
        _logLoading = false;
        _selectedLog.Value = null;
        _logPath = null;
        _logHasFile.Value = false;
        _logNext.Value = null;
        _logPrevious.Clear();
        _logText.Value = "";
        _revision.Value++;
    }

    private async Task LoadLogPage(long offset, bool forward)
    {
        var path = _logPath;
        if (path is null) return;
        var generation = ++_logLoadGeneration;
        _logLoading = true;
        try
        {
            var page = await Store.ReadLogPage(path, offset);
            if (generation != _logLoadGeneration) return;
            if (forward) _logPrevious.Push(_logCurrentOffset);
            _logCurrentOffset = offset;
            _logText.Value = page.Text.Length == 0 ? "日志为空。" : page.Text;
            _logNext.Value = page.Next;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (generation == _logLoadGeneration)
                _logText.Value = $"无法读取日志。{e.Message}";
        }
        finally
        {
            if (generation == _logLoadGeneration)
            {
                _logLoading = false;
                _revision.Value++;
            }
        }
    }

    private void PreviousLog()
    {
        if (_logPrevious.Count == 0 || _logPath is null) return;
        var offset = _logPrevious.Pop();
        _ = LoadLogPage(offset, false);
    }

    private void NextLog()
    {
        if (_logNext.Value is not long offset || _logPath is null) return;
        _ = LoadLogPage(offset, true);
    }

    private void SaveClick()
    {
        try
        {
            var job = SaveForm();
            _status.Value = "任务已保存";
            _toasts.Success("已保存", job.Name);
        }
        catch (Exception e)
        {
            _status.Value = e.Message;
            _toasts.Error("保存失败", e.Message);
        }
        _revision.Value++;
    }

    private void RunClick()
    {
        try
        {
            var form = editor.Value();
            _runMinutes.Value = form.MaxRunMinutes;
            _modal.Value = "run";
        }
        catch (Exception e)
        {
            _status.Value = e.Message;
            _toasts.Error("无法启动", e.Message);
        }
        _revision.Value++;
    }

    private async void ConfirmRun()
    {
        try
        {
            var limit = SyncJob.ValidateMinutes(_runMinutes.Value);
            var form = editor.Value();
            if (engine.IsRunning(form.Id)) { _status.Value = "该任务正在执行。"; return; }
            var job = SaveForm();
            var dry = _dry.Value;
            _modal.Value = "";
            await Execute(job, dry, false, CopyEngine.ManualKey(), limit);
        }
        catch (Exception e) { _status.Value = e.Message; }
        finally { _revision.Value++; }
    }

    private void StopClick()
    {
        var id = editor.Original.Id;
        if (engine.TryStop(id) && engine.IsRunning(id))
            _status.Value = "已请求停止，正在等待 Robocopy 退出…";
        _canStop.Value = false;
        _revision.Value++;
    }

    private async Task PickFolder(bool source)
    {
        try
        {
            var result = await Platform.Files.PickFolderAsync(new FilePickerOptions
            {
                Title = source ? "选择源目录" : "选择目标目录"
            });
            if (result.Status == PickerStatus.Ok && result.Value is { } folder)
            {
                if (source) editor.Source = folder.Path;
                else editor.Destination = folder.Path;
            }
            else if (result.Status == PickerStatus.Unsupported)
                _status.Value = "当前平台不支持选择目录。";
            else if (result.Status == PickerStatus.Failed)
                _status.Value = $"无法选择目录。{result.Error?.Message}";
        }
        catch (Exception e) { _status.Value = e.Message; }
        _revision.Value++;
    }

    private async void SourceClick() => await PickFolder(true);
    private async void DestinationClick() => await PickFolder(false);

    private void DeleteClick()
    {
        var id = editor.Original.Id;
        if (!jobs.Any(j => j.Id == id)) return;
        if (engine.IsRunning(id)) { _status.Value = "请等待任务执行完毕。"; return; }
        RequestConfirm("删除同步任务？", "移除这个任务及其每日调度。已复制的文件和磁盘上的历史记录会保留。",
            "删除任务", true, () => DeleteJob(id));
    }

    private Task DeleteJob(Guid id)
    {
        try
        {
            var name = jobs.Find(j => j.Id == id)?.Name ?? "任务";
            store.Delete(id);
            jobs.RemoveAll(j => j.Id == id);
            latestRuns.Remove(id);
            runCounts.Remove(id);
            LoadEditor(jobs.FirstOrDefault(j => j.Daily) ?? jobs.FirstOrDefault() ?? new SyncJob());
            _toasts.Info("已删除任务", name);
        }
        catch (Exception e) { _status.Value = e.Message; }
        return Task.CompletedTask;
    }

    private void AwakeChanged(bool value)
    {
        try
        {
            WindowsSystem.KeepAwake(value);
            store.SaveSettings(store.Settings with { KeepAwake = value });
            _awake.Value = value;
            _status.Value = value
                ? "已请求 Windows 保持系统唤醒，屏幕仍可关闭。"
                : "已恢复系统默认睡眠策略。";
            _toasts.Info(value ? "保持唤醒已开启" : "保持唤醒已关闭", value ? "屏幕仍可正常关闭。" : "已恢复系统默认睡眠策略。");
        }
        catch (Exception e)
        {
            _awake.Value = !value;
            _status.Value = e.Message;
            try { WindowsSystem.KeepAwake(!value); }
            catch (Exception restoreError) { _status.Value = $"{e.Message} 恢复唤醒状态也失败：{restoreError.Message}"; }
        }
        _revision.Value++;
    }

    private void AutoStartChanged(bool value)
    {
        try
        {
            WindowsSystem.SetAutoStart(value);
            _autoStart.Value = value;
            _status.Value = value ? "已开启开机自动启动。" : "已关闭开机自动启动。";
            _toasts.Info(value ? "开机自启已开启" : "开机自启已关闭", value ? "登录 Windows 后将自动启动 RoboRelay。" : "已从当前用户启动项移除。");
        }
        catch (Exception e)
        {
            _autoStart.Value = WindowsSystem.IsAutoStartEnabled();
            _status.Value = $"无法更改开机自启设置。{e.Message}";
            _toasts.Error("开机自启设置失败", e.Message);
        }
        _revision.Value++;
    }

    private void SettingsClick()
    {
        try { _autoStart.Value = WindowsSystem.IsAutoStartEnabled(); }
        catch (Exception) { /* keep last known value */ }
        _modal.Value = "settings";
        _revision.Value++;
    }

    private void UpdatesClick()
    {
        _modal.Value = "update";
        _revision.Value++;
    }

    private void CloseSettings()
    {
        if (settingsDownloading) return;
        _modal.Value = "";
    }

    private void SaveBark()
    {
        try
        {
            store.SaveSettings(store.Settings with { ProtectedBarkUrl = Bark.Protect(_barkEndpoint.Value) });
            _settingsFeedback.Value = "已保存通知设置";
            _toasts.Success("通知设置已保存", "失败或超时时将推送 Bark 通知。");
        }
        catch (Exception e) { _settingsFeedback.Value = e.Message; }
        _revision.Value++;
    }

    private async void TestBark()
    {
        _settingsBusy.Value = true;
        try
        {
            var value = Bark.Protect(_barkEndpoint.Value);
            if (value.Length == 0) throw new ArgumentException("请先输入 Bark 设备地址。");
            await Bark.Send(value, "RoboRelay", "测试通知");
            _settingsFeedback.Value = "Bark 已接收测试通知";
            _toasts.Success("测试通知已发送", "请查收 Bark 设备推送。");
        }
        catch (ArgumentException e) { _settingsFeedback.Value = e.Message; }
        catch (Exception) { _settingsFeedback.Value = "测试通知发送失败，请检查设备地址和网络。"; }
        finally { _settingsBusy.Value = false; _revision.Value++; }
    }

    private async void UpdateClick()
    {
        _settingsBusy.Value = true;
        try
        {
            if (availableUpdate is null)
            {
                _updateFeedback.Value = "正在检查 GitHub Releases…";
                availableUpdate = await Updater.Check();
                _updateFeedback.Value = availableUpdate is null ? "当前已是最新版本。"
                    : $"发现新版本 {availableUpdate.Version}，安装包 {availableUpdate.Bytes / 1048576d:0.0} MiB。";
                if (availableUpdate is not null) _updateButton.Value = "下载并安装更新";
            }
            else
            {
                settingsDownloading = true;
                _updateFeedback.Value = "正在下载安装包并校验 SHA-256…";
                var file = await Updater.Download(availableUpdate, Path.Combine(store.Root, "updates"));
                settingsDownloading = false;
                RequestDiscard("放弃未保存的修改？", "安装更新前需要放弃当前任务表单中的修改。", "放弃修改",
                    () => InstallUpdate(file));
            }
        }
        catch (Exception e) { _updateFeedback.Value = $"更新失败。{e.Message}"; }
        finally
        {
            settingsDownloading = false;
            _settingsBusy.Value = false;
            _revision.Value++;
        }
    }

    private Task InstallUpdate(string installer)
    {
        if (engine.Busy) { _status.Value = "任务仍在执行，请结束后安装更新。"; return Task.CompletedTask; }
        try
        {
            Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true });
            closingApproved = true;
            window?.Close();
        }
        catch (Exception e) { _status.Value = e.Message; }
        return Task.CompletedTask;
    }

    private async void OpenDataDirectory()
    {
        try { await Platform.Launcher.RevealAsync(store.Root); }
        catch (Exception e) { _updateFeedback.Value = e.Message; }
        _revision.Value++;
    }

    private async void CopyPreview()
    {
        try
        {
            var job = editor.Value();
            await Platform.Clipboard.SetTextAsync(CopyCommand.Display(CopyCommand.Build(job, _dry.Value, null)));
            _status.Value = "命令已复制";
            _toasts.Success("已复制命令", "可直接粘贴到终端执行预览。");
        }
        catch (Exception e) { _status.Value = $"无法复制命令。{e.Message}"; }
        _revision.Value++;
    }

    private void DryChanged(bool value)
    {
        _dry.Value = value;
        Preview();
        _revision.Value++;
    }

    private static decimal ParseClampedDecimal(string value, decimal min, decimal max, decimal fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return min;
        if (decimal.TryParse(value.Trim(), out var parsed))
            return Math.Clamp(Math.Truncate(parsed), min, max);
        return fallback;
    }

    private void SetSearch(string value) { _search.Value = value; _revision.Value++; }
    private void ClearSearch() { _search.Value = ""; _revision.Value++; }
    private void SetActiveTab(string? value) { if (value is not null) { _activeTab.Value = value; _revision.Value++; } }
    private void SetHistoryFilter(string? value)
    {
        if (value is null || value == _historyFilter.Value) return;
        _historyFilter.Value = value;
        EnsureHistorySelection();
        _revision.Value++;
    }

    private void AddSlot() => editor.Slots.Add(new SlotEditor("22:00", editor.MaxRunMinutes));
    private void RemoveSlot(SlotEditor slot) => editor.Slots.Remove(slot);

    private void SetName(string value) => editor.Name = value;
    private void SetSource(string value) => editor.Source = value;
    private void SetDestination(string value) => editor.Destination = value;
    private void SetMaxRunText(string value) => editor.MaxRunMinutes = ParseClampedDecimal(value, 0, SyncJob.MaxRunMinutesLimit, editor.MaxRunMinutes);
    private void StepMaxRun(decimal delta) => editor.MaxRunMinutes = Math.Clamp(editor.MaxRunMinutes + delta, 0, SyncJob.MaxRunMinutesLimit);
    private void SetRunMinutesText(string value) => _runMinutes.Value = ParseClampedDecimal(value, 0, SyncJob.MaxRunMinutesLimit, _runMinutes.Value);
    private void StepRunMinutes(decimal delta) => _runMinutes.Value = Math.Clamp(_runMinutes.Value + delta, 0, SyncJob.MaxRunMinutesLimit);
    private void SetDaily(bool value) => editor.Daily = value;
    private void SetSlotTime(SlotEditor slot, string value) => slot.TimeText = value;
    private void SetSlotMinutesText(SlotEditor slot, string value) => slot.Minutes = ParseClampedDecimal(value, 0, SyncJob.MaxRunMinutesLimit, slot.Minutes);
    private void StepSlotMinutes(SlotEditor slot, decimal delta) => slot.Minutes = Math.Clamp(slot.Minutes + delta, 0, SyncJob.MaxRunMinutesLimit);
    private void SetThreadsText(string value) => editor.Threads = ParseClampedDecimal(value, 1, 128, editor.Threads);
    private void StepThreads(decimal delta) => editor.Threads = Math.Clamp(editor.Threads + delta, 1, 128);
    private void SetRetriesText(string value) => editor.Retries = ParseClampedDecimal(value, 0, 100, editor.Retries);
    private void StepRetries(decimal delta) => editor.Retries = Math.Clamp(editor.Retries + delta, 0, 100);
    private void SetWaitText(string value) => editor.WaitSeconds = ParseClampedDecimal(value, 0, 3600, editor.WaitSeconds);
    private void StepWait(decimal delta) => editor.WaitSeconds = Math.Clamp(editor.WaitSeconds + delta, 0, 3600);
    private void SetEmptyDirectories(bool value) => editor.EmptyDirectories = value;
    private void ToggleEmptyDirectories() => editor.EmptyDirectories = !editor.EmptyDirectories;
    private void SetRestartable(bool value) => editor.Restartable = value;
    private void ToggleRestartable() => editor.Restartable = !editor.Restartable;
    private void SetSkipOlder(bool value) => editor.SkipOlder = value;
    private void ToggleSkipOlder() => editor.SkipOlder = !editor.SkipOlder;
    private void SetFatTimes(bool value) => editor.FatTimes = value;
    private void ToggleFatTimes() => editor.FatTimes = !editor.FatTimes;
    private void SetArguments(string value) => editor.AdditionalArguments = value;
    private void SetExcludeFiles(string value) => editor.ExcludeFiles = value;
    private void SetExcludeDirs(string value) => editor.ExcludeDirs = value;
    private void SetNoFileList(bool value) => editor.NoFileList = value;
    private void ToggleNoFileList() => editor.NoFileList = !editor.NoFileList;
    private void SetNoDirectoryList(bool value) => editor.NoDirectoryList = value;
    private void ToggleNoDirectoryList() => editor.NoDirectoryList = !editor.NoDirectoryList;
    private void SetNotifySuccess(bool value) => editor.NotifySuccess = value;
    private void ToggleNotifySuccess() => editor.NotifySuccess = !editor.NotifySuccess;
}
