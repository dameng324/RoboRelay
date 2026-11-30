using System.Collections.Concurrent;
using System.Diagnostics;

namespace RoboRelay;

public sealed class CopyEngine(Store store)
{
    private readonly ConcurrentDictionary<Guid, byte> active = new();
    public bool Busy => !active.IsEmpty;
    public bool IsRunning(Guid id) => active.ContainsKey(id);
    public static string ManualKey() => Guid.NewGuid().ToString("N");

    public async Task<RunRecord> Run(SyncJob job, bool dry, bool scheduled, string key)
    {
        if (!active.TryAdd(job.Id, 0)) throw new InvalidOperationException("该任务正在执行。");
        try
        {
            var command = CopyCommand.Build(job, dry, store.Log(job.Id, key));
            var run = new RunRecord(job.Id, job.Name, key, scheduled ? "每日" : dry ? "试运行" : "手动",
                DateTimeOffset.Now, CopyCommand.Display(command));
            store.Record(run, replace: false);
            try
            {
                var code = await Task.Run(async () =>
                {
                    CopyCommand.Validate(job);
                    if (!Directory.Exists(job.Source)) throw new DirectoryNotFoundException($"源目录不可用：{job.Source}");
                    CopyCommand.RejectOverlap(WindowsSystem.PhysicalPath(job.Source), WindowsSystem.PhysicalPath(job.Destination));
                    using var process = Process.Start(command) ?? throw new IOException("无法启动 Robocopy。");
                    await process.WaitForExitAsync();
                    return process.ExitCode;
                });
                run = run with { ExitCode = code, Result = code is >= 0 and < 8 ? "成功" : "失败",
                    Detail = Describe(code) };
            }
            catch (Exception e) { run = run with { Result = "失败", Detail = e.Message }; }
            run = run with { Ended = DateTimeOffset.Now };
            store.Record(run);
            if (run.Result == "失败" || job.NotifySuccess)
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
