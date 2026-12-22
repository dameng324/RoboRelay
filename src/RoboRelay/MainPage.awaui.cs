using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AwAUI.Platform;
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

    private static readonly WindowSubclassProc PowerMessageHandler = HandlePowerMessage;
    private static readonly UIntPtr PowerSubclassId = new(1);

    private readonly Store store;
    private readonly CopyEngine engine;
    private readonly List<SyncJob> jobs;
    private readonly DailyClock clock = new(DateTime.Now);
    private readonly Timer timer;
    private readonly Stack<long> _logPrevious = [];
    private JobEditor editor = null!;
    private Window? window;
    private bool dirty, closingApproved, disposed;
    private bool outputReading, outputSettled, settingsDownloading;
    private bool _logLoading;
    private long _logCurrentOffset;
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
    private readonly State<string> _view = new("edit");
    private readonly State<string> _heading = new("新建同步任务");
    private readonly State<string> _schedule = new("单向复制 · 手动执行");
    private readonly State<string> _status = new("");
    private readonly State<string> _preview = new("");
    private readonly State<bool> _canPreview = new(false);
    private readonly State<bool> _busy = new(false);
    private readonly State<bool> _canStop = new(false);
    private readonly State<bool> _dry = new(false);
    private readonly State<bool> _awake = new(false);
    private readonly State<bool> _scheduleExpanded = new(false);
    private readonly State<bool> _copyOptionsExpanded = new(false);
    private readonly State<bool> _filterOptionsExpanded = new(false);
    private readonly State<string> _modal = new("");
    private readonly State<string> _modalTitle = new("");
    private readonly State<string> _modalMessage = new("");
    private readonly State<string> _modalAction = new("");
    private readonly State<bool> _modalDanger = new(false);
    private readonly State<decimal> _runMinutes = new(0);
    private readonly State<string> _barkEndpoint = new("");
    private readonly State<string> _settingsFeedback = new("");
    private readonly State<string> _updateButton = new("检查更新");
    private readonly State<bool> _settingsBusy = new(false);
    private readonly State<string> _outputStatus = new("");
    private readonly State<string> _outputLimit = new("");
    private readonly State<string> _outputText = new("");
    private readonly State<string> _logText = new("");
    private readonly State<long?> _logNext = new((long?)null);
    private readonly State<RunRecord?> _outputRun = new((RunRecord?)null);
    private readonly State<RunRecord?> _selectedLog = new((RunRecord?)null);

    public MainPage(Store store)
    {
        this.store = store;
        engine = new CopyEngine(store);
        jobs = store.LoadJobs();
        LoadEditor(jobs.FirstOrDefault() ?? new SyncJob());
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
        target.MinWidth = 780;
        target.MinHeight = 580;
        target.Opened += _ =>
        {
            clock.PowerChanged(false, DateTime.Now);
            timer.Change(500, 500);
            AttachPowerMessageHook(target);
        };
        target.ClosingRequested += WindowClosing;
        target.Closed += _ => Dispose();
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
        _status.Value = $"无法监听 Windows 睡眠事件。{new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message}";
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
        WindowsSystem.KeepAwake(false);
    }

    private string JobClass(SyncJob job) =>
        job.Id == editor.Original.Id ? "job-button selected" : "job-button";

    private string JobSubtitle(SyncJob job) => engine.IsRunning(job.Id) ? "执行中" :
        job.Daily && job.Slots.Length > 0
            ? job.Slots.Length == 1 ? $"每日  {job.Slots[0].Time:HH:mm}" : $"每日 {job.Slots.Length} 次"
            : "手动执行";

    private string HistorySummary(RunRecord run)
    {
        var code = run.ExitCode is int c ? $"返回码 {c}　" : "";
        var limit = run.MaxRunMinutes switch
        {
            null => "",
            0 => "不限时",
            var minutes => $"时限 {minutes} 分钟"
        };
        var elapsed = run.Ended is { } end ? $"耗时 {(end - run.Started).TotalSeconds:0.#} 秒" : "";
        return $"{code}{elapsed}　{limit}　{run.Notification}".Trim();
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
        _scheduleExpanded.Value = _copyOptionsExpanded.Value = _filterOptionsExpanded.Value = false;
        _view.Value = "edit";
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
            RefreshHistory(job.Id);
            _revision.Value++;
            var result = await pending;
            _status.Value = $"{job.Name} · {result.Mode}{result.Result}  {result.Detail}  {result.Notification}";
        }
        catch (Exception e) { _status.Value = e.Message; }
        finally
        {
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

    private void HistoryClick()
    {
        _outputRun.Value = null;
        _selectedLog.Value = null;
        if (_view.Value == "history")
        {
            _view.Value = "edit";
        }
        else
        {
            _historyRuns = store.Runs(editor.Original.Id).ToList();
            _view.Value = "history";
        }
        _revision.Value++;
    }

    private void LiveClick()
    {
        if (_outputRun.Value is not null)
        {
            _outputRun.Value = null;
            _view.Value = "edit";
            _revision.Value++;
            return;
        }

        var id = editor.Original.Id;
        if (engine.ActiveRunKey(id) is not { } key) return;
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
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(_outputRun.Value, observed))
                _outputStatus.Value = $"暂时无法读取实时输出。{e.Message}";
        }
        finally { outputReading = false; }
    }

    private void OpenHistoryLog(RunRecord run)
    {
        if (_logLoading) return;
        _selectedLog.Value = run;
        _logPrevious.Clear();
        _logCurrentOffset = 0;
        _logPath = store.Log(run.JobId, run.Key);
        _ = LoadLogPage(0, false);
    }

    private async Task LoadLogPage(long offset, bool forward)
    {
        if (_logPath is null || _logLoading) return;
        _logLoading = true;
        try
        {
            var page = await Store.ReadLogPage(_logPath, offset);
            if (forward) _logPrevious.Push(_logCurrentOffset);
            _logCurrentOffset = offset;
            _logText.Value = page.Text.Length == 0 ? "日志为空。" : page.Text;
            _logNext.Value = page.Next;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logText.Value = $"无法读取日志。{e.Message}";
        }
        finally
        {
            _logLoading = false;
            _revision.Value++;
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
        try { SaveForm(); _status.Value = "任务已保存"; }
        catch (Exception e) { _status.Value = e.Message; }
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
        catch (Exception e) { _status.Value = e.Message; }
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
            store.Delete(id);
            jobs.RemoveAll(j => j.Id == id);
            LoadEditor(jobs.FirstOrDefault() ?? new SyncJob());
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

    private void SettingsClick()
    {
        _modal.Value = "settings";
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
                _settingsFeedback.Value = "正在检查 GitHub Releases…";
                availableUpdate = await Updater.Check();
                _settingsFeedback.Value = availableUpdate is null ? "当前已是最新版本。"
                    : $"发现新版本 {availableUpdate.Version}，安装包 {availableUpdate.Bytes / 1048576d:0.0} MiB。";
                if (availableUpdate is not null) _updateButton.Value = "下载并安装更新";
            }
            else
            {
                settingsDownloading = true;
                _settingsFeedback.Value = "正在下载安装包并校验 SHA-256…";
                var file = await Updater.Download(availableUpdate, Path.Combine(store.Root, "updates"));
                settingsDownloading = false;
                RequestDiscard("放弃未保存的修改？", "安装更新前需要放弃当前任务表单中的修改。", "放弃修改",
                    () => InstallUpdate(file));
            }
        }
        catch (Exception e) { _settingsFeedback.Value = $"更新失败。{e.Message}"; }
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
        catch (Exception e) { _settingsFeedback.Value = e.Message; }
        _revision.Value++;
    }

    private async void CopyPreview()
    {
        try
        {
            var job = editor.Value();
            await Platform.Clipboard.SetTextAsync(CopyCommand.Display(CopyCommand.Build(job, _dry.Value, null)));
            _status.Value = "命令已复制";
        }
        catch (Exception e) { _status.Value = $"无法复制命令。{e.Message}"; }
        _revision.Value++;
    }

    private void DryChanged(bool? value)
    {
        _dry.Value = value == true;
        Preview();
        _revision.Value++;
    }

    private void AddSlot() => editor.Slots.Add(new SlotEditor("", editor.MaxRunMinutes));
    private void RemoveSlot(SlotEditor slot) => editor.Slots.Remove(slot);
    private void ToggleSchedule() => _scheduleExpanded.Value = !_scheduleExpanded.Value;
    private void ToggleCopyOptions() => _copyOptionsExpanded.Value = !_copyOptionsExpanded.Value;
    private void ToggleFilterOptions() => _filterOptionsExpanded.Value = !_filterOptionsExpanded.Value;

    private void SetName(string value) => editor.Name = value;
    private void SetSource(string value) => editor.Source = value;
    private void SetDestination(string value) => editor.Destination = value;
    private void SetMaxRun(double? value) => editor.MaxRunMinutes = (decimal)(value ?? 0);
    private void SetDaily(bool? value) => editor.Daily = value == true;
    private void SetSlotTime(SlotEditor slot, string value) => slot.TimeText = value;
    private void SetSlotMinutes(SlotEditor slot, double? value) => slot.Minutes = (decimal)(value ?? 0);
    private void SetThreads(double? value) => editor.Threads = (decimal)(value ?? 1);
    private void SetRetries(double? value) => editor.Retries = (decimal)(value ?? 0);
    private void SetWait(double? value) => editor.WaitSeconds = (decimal)(value ?? 0);
    private void SetEmptyDirectories(bool? value) => editor.EmptyDirectories = value == true;
    private void SetRestartable(bool? value) => editor.Restartable = value == true;
    private void SetSkipOlder(bool? value) => editor.SkipOlder = value == true;
    private void SetFatTimes(bool? value) => editor.FatTimes = value == true;
    private void SetArguments(string value) => editor.AdditionalArguments = value;
    private void SetExcludeFiles(string value) => editor.ExcludeFiles = value;
    private void SetExcludeDirs(string value) => editor.ExcludeDirs = value;
    private void SetNoFileList(bool? value) => editor.NoFileList = value == true;
    private void SetNoDirectoryList(bool? value) => editor.NoDirectoryList = value == true;
    private void SetNotifySuccess(bool? value) => editor.NotifySuccess = value == true;
}
