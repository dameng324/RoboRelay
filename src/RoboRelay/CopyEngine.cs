using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;

namespace RoboRelay;

public sealed class CopyEngine(Store store)
{
    private readonly ConcurrentDictionary<Guid, ActiveRun> active = new();
    public bool Busy => !active.IsEmpty;
    public bool IsRunning(Guid id) => active.ContainsKey(id);
    internal string? ActiveRunKey(Guid id) => active.GetValueOrDefault(id)?.Key;
    public bool CanStop(Guid id) => active.TryGetValue(id, out var run) && run.CanStop;
    public bool TryStop(Guid id) => active.TryGetValue(id, out var run) && run.TryStop();
    public static string ManualKey() => Guid.NewGuid().ToString("N");

    public async Task<RunRecord> Run(SyncJob job, bool dry, bool scheduled, string key, int? maxRunMinutes = null)
    {
        var limit = SyncJob.ValidateMinutes(maxRunMinutes ?? job.MaxRunMinutes);
        using var execution = new ActiveRun(key);
        if (!active.TryAdd(job.Id, execution)) throw new InvalidOperationException("该任务正在执行。");
        try
        {
            var run = new RunRecord(job.Id, job.Name, key, scheduled ? "每日" : dry ? "试运行" : "手动",
                DateTimeOffset.Now, "") { MaxRunMinutes = limit };
            ProcessStartInfo? command = null;
            try
            {
                command = CopyCommand.Build(job, dry, store.Log(job.Id, key));
                run = run with { Command = CopyCommand.Display(command) };
            }
            catch (ArgumentException e) { run = run with { Result = "失败", Detail = e.Message }; }
            store.Record(run, replace: false);
            try
            {
                if (command != null)
                {
                    var code = await Execute(job, command, limit, execution.Token);
                    run = run with { ExitCode = code, Result = code is >= 0 and < 8 ? "成功" : "失败",
                        Detail = Describe(code) };
                }
            }
            catch (OperationCanceledException) when (execution.Token.IsCancellationRequested)
            {
                run = run with { Result = "已停止", Detail = "用户停止了本次执行。" };
            }
            catch (OperationCanceledException)
            {
                run = run with { Result = "超时", Detail = $"达到最大执行时间 {limit} 分钟，任务已终止。" };
            }
            catch (Exception e) { run = run with { Result = "失败", Detail = e.Message }; }
            finally { execution.Complete(); }
            run = run with { Ended = DateTimeOffset.Now };
            store.Record(run);
            if (run.Result is "失败" or "超时" || (run.Result == "成功" && job.NotifySuccess))
            {
                try
                {
                    var secret = store.Settings.ProtectedBarkUrl;
                    if (secret.Length > 0)
                    {
                        await Bark.Send(secret, $"RoboRelay · {run.Mode}{run.Result}", $"{job.Name}\n{run.Detail}");
                        run = run with { Notification = "Bark 已接收" };
                    }
                }
                catch (Exception e)
                {
                    run = run with { Notification = $"Bark 发送失败（{e.GetType().Name}）" };
                }
                store.Record(run);
            }
            return run;
        }
        finally { active.TryRemove(job.Id, out _); }
    }

    private static async Task<int> Execute(SyncJob job, ProcessStartInfo command, int limit, CancellationToken stop)
    {
        CopyCommand.Validate(job);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stop);
        if (limit > 0)
            cancellation.CancelAfter(TimeSpan.FromMinutes(limit));
        var token = cancellation.Token;

        // Network directory lookups may block. A late lookup cannot launch a copy after timeout.
        await Task.Run(() =>
        {
            if (!Directory.Exists(job.Source)) throw new DirectoryNotFoundException($"源目录不可用：{job.Source}");
            CopyCommand.RejectOverlap(WindowsSystem.PhysicalPath(job.Source), WindowsSystem.PhysicalPath(job.Destination));
        }, token).WaitAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(command) ?? throw new IOException("无法启动 Robocopy。");
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (process.HasExited) return process.ExitCode;
            try { process.Kill(); }
            catch (Exception e) when (e is (InvalidOperationException or Win32Exception) && process.HasExited)
            {
                return process.ExitCode;
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        return process.ExitCode;
    }

    private sealed class ActiveRun(string key) : IDisposable
    {
        private readonly CancellationTokenSource stop = new();
        private bool acceptingStop = true;

        public string Key { get; } = key;
        public CancellationToken Token => stop.Token;
        public bool CanStop
        {
            get { lock (stop) return acceptingStop && !stop.IsCancellationRequested; }
        }

        public bool TryStop()
        {
            lock (stop)
            {
                if (!acceptingStop || stop.IsCancellationRequested) return false;
                stop.Cancel();
                return true;
            }
        }

        public void Complete()
        {
            lock (stop) acceptingStop = false;
        }

        public void Dispose()
        {
            lock (stop)
            {
                acceptingStop = false;
                stop.Dispose();
            }
        }
    }

    private static string Describe(int code)
    {
        if (code is < 0 or >= 8) return $"Robocopy 返回 {code}，请查看日志。";
        if (code == 0) return "两端已一致，无需复制。";
        var parts = new List<string>();
        if ((code & 1) != 0) parts.Add("存在需复制的文件");
        if ((code & 2) != 0) parts.Add("目标有额外项目");
        if ((code & 4) != 0) parts.Add("检测到不匹配项目");
        return string.Join("，", parts) + "。";
    }
}
