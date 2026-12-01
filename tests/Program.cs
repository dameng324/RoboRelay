using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using RoboRelay;

var root = Directory.CreateTempSubdirectory("RoboRelay-check-").FullName;
try
{
    void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }
    var store = new Store(Path.Combine(root, "database"));
    var minimalStore = new Store(Path.Combine(root, "minimal-profile"));
    File.WriteAllText(Path.Combine(minimalStore.Root, "jobs", "minimal.json"), """{"Name":"Minimal"}""");
    var minimal = minimalStore.LoadJobs().Single();
    Check(minimal.Threads == 8 && minimal.Restartable && minimal.ExcludeFiles == "" && minimal.MaxRunMinutes == 0,
        "absent fields retain task defaults including unlimited runtime");
    Check(minimal.AdditionalArguments == "" && !minimal.NoFileList && !minimal.NoDirectoryList,
        "existing tasks keep standard file and directory output");
    File.WriteAllText(Path.Combine(minimalStore.Root, "jobs", "legacy.json"),
        """{"Name":"Legacy","Time":"09:15:00","MaxRunMinutes":37,"Daily":true}""");
    var legacy = minimalStore.LoadJobs().Single(j => j.Name == "Legacy");
    Check(legacy.Slots.SequenceEqual([new DailySlot(new(9, 15), 37)]) && legacy.MaxRunMinutes == 37,
        "legacy time and shared limit migrate together");
    var engine = new CopyEngine(store);
    var source = Directory.CreateDirectory(Path.Combine(root, "源 & files")).FullName;
    var target = Path.Combine(root, "target copy");
    File.WriteAllText(Path.Combine(source, "report.txt"), "backup evidence");
    File.WriteAllText(Path.Combine(source, "scratch.tmp"), "ignored");
    Directory.CreateDirectory(Path.Combine(source, "empty"));
    var job = CopyCommand.Validate(new SyncJob { Name = "Documents", Source = source, Destination = target,
        ExcludeFiles = "*.tmp;other*", Slots = [new(new(12, 0), 3), new(new(18, 30), 7)], Daily = true });
    store.Save(job);
    store.Save(job with { Id = Guid.NewGuid(), Name = "Secondary", Daily = false });
    Check(new Store(store.Root).LoadJobs().Count == 2, "multiple jobs survive reload");
    var dry = await engine.Run(job, true, false, CopyEngine.ManualKey());
    Check(dry.Result == "成功" && !Directory.Exists(target) && dry.Command.Contains("/L ") &&
        File.ReadAllText(store.Log(job.Id, dry.Key), Encoding.Unicode).Contains("report.txt"), "real Robocopy /L logs without creating destination");
    var dryLogPath = store.Log(job.Id, dry.Key);
    var preview = await Store.ReadLogPage(dryLogPath, 0);
    Check(preview.Text == File.ReadAllText(dryLogPath, Encoding.Unicode) && preview.Next == null,
        "inline viewer reads the complete Unicode Robocopy log");
    var largeLog = Path.Combine(root, "large.log");
    var expectedLog = new string('中', 12_286) + "📁\r\n" + string.Concat(Enumerable.Repeat("历史文件.txt\r\n", 3_000));
    await File.WriteAllTextAsync(largeLog, expectedLog, Encoding.Unicode);
    var assembledLog = new StringBuilder();
    long? offset = 0;
    int pages = 0;
    while (offset is long start)
    {
        var page = await Store.ReadLogPage(largeLog, start);
        assembledLog.Append(page.Text);
        offset = page.Next;
        pages++;
    }
    Check(pages > 1 && assembledLog.ToString() == expectedLog, "large inline log pages preserve Unicode and line boundaries");
    var tail = await Store.ReadLogTail(largeLog);
    Check(tail.Trimmed && tail.Text.Length <= 12_288 && !tail.Text.Contains('\uFFFD') &&
        expectedLog.EndsWith(tail.Text, StringComparison.Ordinal), "live tail reads a bounded Unicode suffix");
    var copied = await engine.Run(job, false, false, CopyEngine.ManualKey());
    Check(copied.ExitCode == 1 && File.ReadAllText(Path.Combine(target, "report.txt")) == "backup evidence" &&
        Directory.Exists(Path.Combine(target, "empty")) && !File.Exists(Path.Combine(target, "scratch.tmp")), "Unicode/space paths, filters and empty directories");
    File.WriteAllText(Path.Combine(target, "target only.txt"), "keep");
    var later = await engine.Run(job, false, false, CopyEngine.ManualKey());
    Check(later.ExitCode == 2 && later.Result == "成功" && File.Exists(Path.Combine(target, "target only.txt")), "extra destination files preserved");
    try { CopyCommand.Validate(job with { Destination = Path.Combine(source, "child") }); throw new Exception("nested target accepted"); }
    catch (ArgumentException) { Console.WriteLine("PASS overlapping directories rejected"); }
    var due = new DateTime(2026, 10, 1, 12, 0, 0);
    var clock = new DailyClock(due.AddMilliseconds(-300));
    Check(clock.Tick(due.AddMilliseconds(100), [job]).Count == 1 && clock.Tick(due.AddMilliseconds(700), [job]).Count == 0, "live timer crossing dispatched once");
    Check(new DailyClock(due.AddMinutes(30)).Tick(due.AddMinutes(30).AddSeconds(1), [job]).Count == 0, "startup after due skips");
    var sleeping = new DailyClock(due.AddMilliseconds(-200));
    sleeping.PowerChanged(true, due.AddMilliseconds(-100));
    Check(sleeping.Tick(due, [job]).Count == 0, "suspended timer skips due time");
    sleeping.PowerChanged(false, due.AddMilliseconds(300));
    Check(sleeping.Tick(due.AddMilliseconds(500), [job]).Count == 0 &&
        new DailyClock(due.AddSeconds(-10)).Tick(due.AddSeconds(9), [job]).Count == 0, "resume and clock gap skip missed execution");
    var evening = due.AddHours(6).AddMinutes(30);
    var second = new DailyClock(evening.AddSeconds(-1)).Tick(evening, [job]).Single();
    Check(second.Due == evening && second.Slot.MaxRunMinutes == 7 &&
        DailyClock.Next(job, due, _ => false) == evening &&
        DailyClock.Next(job, evening, _ => false) == due.AddDays(1), "second time slot and next-day rollover");
    var legacyId = Guid.NewGuid();
    store.Record(new RunRecord(legacyId, "Legacy", "daily-20261001", "每日", new DateTimeOffset(due), ""));
    Check(store.HasDaily(legacyId, due) && !store.HasDaily(legacyId, evening), "legacy claim only covers its own time slot");
    var slotEditor = new JobEditor(job);
    slotEditor.Slots.Add(new("12:00", 0));
    try { slotEditor.Value(); throw new Exception("duplicate time accepted"); }
    catch (ArgumentException) { }
    slotEditor.Slots[^1].TimeText = "08:15";
    var edited = slotEditor.Value() with { Id = Guid.NewGuid() };
    store.Save(edited);
    Check(store.LoadJobs().Single(j => j.Id == edited.Id).Slots.SequenceEqual(
        [new DailySlot(new(8, 15), 0), new(new(12, 0), 3), new(new(18, 30), 7)]), "independent slot limits round trip");
    var dailyKey = Store.DailyKey(due);
    await engine.Run(job, false, true, dailyKey);
    Check(store.HasDaily(job.Id, due) && !store.HasDaily(job.Id, evening) &&
        DailyClock.Next(job, due.AddMinutes(-10), time => store.HasDaily(job.Id, time)) == evening,
        "same-day slot is still eligible after first claim and a clock rollback");
    try { await engine.Run(job, false, true, dailyKey); throw new Exception("duplicate daily start accepted"); }
    catch (IOException) { Console.WriteLine("PASS duplicate daily claim refused"); }
    Check(store.Runs(job.Id).Count() == 4, "per-job history retained");

    var parameterSource = Directory.CreateDirectory(Path.Combine(root, "parameter source")).FullName;
    var listedFolder = Directory.CreateDirectory(Path.Combine(parameterSource, "日志目录")).FullName;
    File.WriteAllText(Path.Combine(listedFolder, "文件 有空格.txt"), "custom option fixture");
    File.WriteAllText(Path.Combine(listedFolder, "ignore.txt"), "excluded");
    var parameterEditor = new JobEditor(job with { Id = Guid.NewGuid(), Name = "Custom options", Source = parameterSource,
        Destination = Path.Combine(root, "parameter target"), AdditionalArguments = """
        "文件 有空格.txt" /MAXAGE:30 /LFSM:1m
        """ });
    parameterEditor.NoFileList = true;
    parameterEditor.NoDirectoryList = true;
    store.Save(parameterEditor.Value());
    var parameterJob = store.LoadJobs().Single(j => j.Id == parameterEditor.Original.Id);
    Check(parameterJob.NoFileList && parameterJob.NoDirectoryList && parameterJob.AdditionalArguments == parameterEditor.AdditionalArguments,
        "custom parameters and both Robocopy logging options round-trip");
    var parameterArgs = CopyCommand.Build(parameterJob, true, null).ArgumentList;
    Check(parameterArgs[2] == "文件 有空格.txt" && parameterArgs.Contains("/MAXAGE:30") && parameterArgs.Contains("/L") &&
        !parameterArgs.Contains("/Z") && !parameterArgs.Any(argument => argument.StartsWith("/MT:")),
        "Windows quoting and low-space mode produce valid preview arguments");
    foreach (var token in new[] { "-l", "/UNILOG+:test.log", "\"/JOB:sample.rcj\"", "-save:sample.rcj", "/REG", "\"unfinished" })
    {
        try { CopyCommand.Build(parameterJob with { AdditionalArguments = token }, true, null); throw new Exception("conflicting argument accepted"); }
        catch (ArgumentException) { }
    }
    Console.WriteLine("PASS custom options preserve application-owned execution and logging switches");
    async Task<string> ListWith(bool hideFiles, bool hideDirectories)
    {
        var listing = await engine.Run(parameterJob with { NoFileList = hideFiles, NoDirectoryList = hideDirectories },
            true, false, CopyEngine.ManualKey());
        Check(listing.Result == "成功" && !Directory.Exists(parameterJob.Destination),
            $"custom flags work with real read-only Robocopy /L (exit {listing.ExitCode})");
        return File.ReadAllText(store.Log(parameterJob.Id, listing.Key), Encoding.Unicode);
    }
    var noFiles = await ListWith(true, false);
    var noDirectories = await ListWith(false, true);
    var hidden = await ListWith(true, true);
    // Robocopy includes the quoted file filter in its header regardless of /NFL.
    int FileMentions(string output) => output.Split("文件 有空格.txt", StringSplitOptions.None).Length - 1;
    Check(noFiles.Contains("日志目录") && FileMentions(noFiles) == 1 &&
        FileMentions(noDirectories) > 1 &&
        !hidden.Contains("日志目录") && FileMentions(hidden) == 1,
        "/NFL and /NDL independently suppress file and directory details without changing the copy result");
    var customCopy = await engine.Run(parameterJob, false, false, CopyEngine.ManualKey());
    Check(customCopy.Result == "成功" && File.Exists(Path.Combine(parameterJob.Destination, "日志目录", "文件 有空格.txt")) &&
        !File.Exists(Path.Combine(parameterJob.Destination, "日志目录", "ignore.txt")), "real copy applies custom quoted file filter");
    var extra = Path.Combine(parameterJob.Destination, "destination-only.txt");
    File.WriteAllText(extra, "keep this during dry run");
    var mirrorPreview = await engine.Run(parameterJob with { AdditionalArguments = "/MIR" }, true, false, CopyEngine.ManualKey());
    Check(mirrorPreview.Result == "成功" && File.Exists(extra), "custom mirror preview keeps destination-only files");

    var web = WebApplication.CreateBuilder();
    web.Logging.ClearProviders();
    web.WebHost.UseUrls("http://127.0.0.1:0");
    await using var server = web.Build();
    var messages = new List<string>();
    server.MapPost("/bark/push", async (HttpRequest request) =>
    {
        using var body = await JsonDocument.ParseAsync(request.Body);
        if (body.RootElement.GetProperty("device_key").GetString() != "test-device") return Results.BadRequest();
        messages.Add(body.RootElement.GetProperty("title").GetString()!);
        return Results.Text("{\"code\":200}", "application/json");
    });
    byte[] sample = "test installer bytes"u8.ToArray();
    server.MapGet("/asset", () => Results.Bytes(sample));
    await server.StartAsync();
    var address = server.Urls.Single();
    store.SaveSettings(new(Bark.Protect(address + "/bark/test-device"), true));
    Check(!File.ReadAllText(Path.Combine(store.Root, "settings.json")).Contains("test-device"), "Bark device key protected by DPAPI");
    var failed = await engine.Run(job with { Source = Path.Combine(root, "missing") }, false, false, CopyEngine.ManualKey());
    Check(failed.Result == "失败" && failed.Notification == "Bark 已接收" && messages.Count == 1, "failed job posts to Bark");
    await engine.Run(job, false, false, CopyEngine.ManualKey());
    Check(messages.Count == 1, "success notification off by default");
    await engine.Run(job with { NotifySuccess = true }, false, false, CopyEngine.ManualKey());
    Check(messages.Count == 2 && messages.Last().Contains("成功"), "opt-in success notification");

    var timedEditor = new JobEditor(job with { Id = Guid.NewGuid(), Name = "Timed copy",
        Destination = Path.Combine(root, "timed target"), WaitSeconds = 120, Retries = 1 });
    timedEditor.MaxRunMinutes = 17;
    timedEditor.Slots[0].Minutes = 1;
    store.Save(timedEditor.Value());
    var timedJob = store.LoadJobs().Single(j => j.Id == timedEditor.Original.Id);
    Check(new JobEditor(timedJob).MaxRunMinutes == 17 && timedJob.Slots[0].MaxRunMinutes == 1, "time limit round trips from editor through storage");
    var heldFile = Path.Combine(source, "blocked.txt");
    var timer = Stopwatch.StartNew();
    var key = Store.DailyKey(DateTime.Today.Add(timedJob.Slots[0].Time.ToTimeSpan()));
    var log = store.Log(timedJob.Id, key);
    using (var held = new FileStream(heldFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    {
        held.Write("locked until after timeout"u8);
        held.Flush();
        var pending = engine.Run(timedJob, false, true, key, timedJob.Slots[0].MaxRunMinutes);
        string output = "";
        while (!pending.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (File.Exists(log))
            {
                output = (await Store.ReadLogTail(log)).Text;
                if (output.Contains("blocked.txt", StringComparison.Ordinal)) break;
            }
            await Task.Delay(100);
        }
        Check(!pending.IsCompleted && engine.IsRunning(timedJob.Id) && output.Contains("blocked.txt", StringComparison.Ordinal),
            "locked filename is readable from the real Robocopy output while the process is waiting to retry");
        var timed = await pending.WaitAsync(TimeSpan.FromSeconds(85));
        Check(timed.MaxRunMinutes == 1 && timed.Result == "超时" && timed.Mode == "每日" && timed.ExitCode == null && timed.Ended != null &&
            timer.Elapsed >= TimeSpan.FromSeconds(59) && !engine.IsRunning(timedJob.Id), "deadline ends a blocked scheduled copy");
        using var releasedLog = File.Open(log, FileMode.Open, FileAccess.Read, FileShare.None);
        Check(store.Runs(timedJob.Id).Single().Result == "超时" && timed.Notification == "Bark 已接收" &&
            messages.Last().Contains("超时"), "timeout is saved and routed to failure notifications");
    }
    var trial = await engine.Run(timedJob, true, false, CopyEngine.ManualKey(), 0);
    Check(trial.Result == "成功" && trial.MaxRunMinutes == 0 &&
        store.LoadJobs().Single(j => j.Id == timedJob.Id).MaxRunMinutes == 17,
        "one-off unlimited dry run leaves saved default intact");
    var retry = await engine.Run(timedJob, false, false, CopyEngine.ManualKey());
    Check(retry.MaxRunMinutes == 17 && retry.Result == "成功" && File.ReadAllText(Path.Combine(timedJob.Destination, "blocked.txt")) == "locked until after timeout",
        "task can run again after its timeout");

    var stoppedJob = timedJob with { Id = Guid.NewGuid(), Destination = Path.Combine(root, "stopped target"), MaxRunMinutes = 0, NotifySuccess = true };
    var stopKey = CopyEngine.ManualKey();
    var stopLog = store.Log(stoppedJob.Id, stopKey);
    var messagesBeforeStop = messages.Count;
    using (File.Open(heldFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var pending = engine.Run(stoppedJob, false, false, stopKey);
        var wait = Stopwatch.StartNew();
        while (!pending.IsCompleted && wait.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (File.Exists(stopLog) && (await Store.ReadLogTail(stopLog)).Text.Contains("blocked.txt", StringComparison.Ordinal)) break;
            await Task.Delay(100);
        }
        Check(wait.Elapsed < TimeSpan.FromSeconds(10) && !pending.IsCompleted && engine.TryStop(stoppedJob.Id) &&
            !engine.TryStop(stoppedJob.Id), "active copy can be stopped by the user with no configured deadline");
        var stopped = await pending.WaitAsync(TimeSpan.FromSeconds(6));
        using var closedLog = File.Open(stopLog, FileMode.Open, FileAccess.Read, FileShare.None);
        Check(stopped.Result == "已停止" && stopped.Ended != null && stopped.ExitCode == null &&
            !engine.IsRunning(stoppedJob.Id) && !engine.CanStop(stoppedJob.Id) &&
            store.Runs(stoppedJob.Id).Single().Result == "已停止" && messages.Count == messagesBeforeStop,
            "user stop waits for process exit, records the result, and does not send a Bark notification");
    }
    Check((await engine.Run(stoppedJob, false, false, CopyEngine.ManualKey())).Result == "成功",
        "stopped task can run again");
    var package = new ReleasePackage(new(0, 2, 0), "sample.exe", new Uri(address + "/asset"), sample.Length,
        Convert.ToHexString(SHA256.HashData(sample)));
    var folder = Path.Combine(root, "updates");
    Check(File.Exists(await Updater.Download(package, folder)), "updater verifies downloaded bytes");
    try { await Updater.Download(package with { Sha256 = new string('0', 64) }, folder); throw new Exception("corrupt update accepted"); }
    catch (InvalidDataException) { Check(Directory.GetFiles(folder, "*.exe", SearchOption.AllDirectories).Length == 1, "digest mismatch discards download"); }
    var orphan = copied with { Key = CopyEngine.ManualKey(), Ended = null, Result = "执行中" };
    store.Record(orphan);
    store.Recover();
    Check(store.Runs(job.Id).Single(r => r.Key == orphan.Key).Result == "中断", "interrupted execution recovered");
    await server.StopAsync();

    if (args.Contains("--released"))
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RoboRelay-ReleaseCheck");
        using var release = JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{Updater.Repository}/releases/latest"));
        var published = Updater.Select(release.RootElement, new Version(0, 0, 0))!;
        Check(published.Version == Updater.Current && await Updater.Check() == null, "public update feed matches shipped version");
        Check(File.Exists(await Updater.Download(published, folder)), "download and SHA-256 verification of public installer");
    }
}
finally
{
    var parent = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
    if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(root)), parent, StringComparison.OrdinalIgnoreCase)
        && Path.GetFileName(root).StartsWith("RoboRelay-check-", StringComparison.Ordinal))
        Directory.Delete(root, recursive: true);
}
