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
    var engine = new CopyEngine(store);
    var source = Directory.CreateDirectory(Path.Combine(root, "源 & files")).FullName;
    var target = Path.Combine(root, "target copy");
    File.WriteAllText(Path.Combine(source, "report.txt"), "backup evidence");
    File.WriteAllText(Path.Combine(source, "scratch.tmp"), "ignored");
    Directory.CreateDirectory(Path.Combine(source, "empty"));
    var job = CopyCommand.Validate(new SyncJob { Name = "Documents", Source = source, Destination = target,
        ExcludeFiles = "*.tmp;other*", Time = new(12, 0), Daily = true });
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
    var dailyKey = Store.DailyKey(DateOnly.FromDateTime(due));
    await engine.Run(job, false, true, dailyKey);
    Check(store.HasDaily(job.Id, DateOnly.FromDateTime(due)), "daily claim recorded");
    try { await engine.Run(job, false, true, dailyKey); throw new Exception("duplicate daily start accepted"); }
    catch (IOException) { Console.WriteLine("PASS duplicate daily claim refused"); }
    Check(store.Runs(job.Id).Count() == 4, "per-job history retained");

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
    timedEditor.MaxRunMinutes = 1;
    store.Save(timedEditor.Value());
    var timedJob = store.LoadJobs().Single(j => j.Id == timedEditor.Original.Id);
    Check(new JobEditor(timedJob).MaxRunMinutes == 1, "time limit round trips from editor through storage");
    var heldFile = Path.Combine(source, "blocked.txt");
    var timer = Stopwatch.StartNew();
    var key = Store.DailyKey(DateOnly.FromDateTime(DateTime.Now));
    var log = store.Log(timedJob.Id, key);
    using (var held = new FileStream(heldFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    {
        held.Write("locked until after timeout"u8);
        held.Flush();
        var pending = engine.Run(timedJob, false, true, key);
        while (!File.Exists(log) && !pending.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(100);
        Check(File.Exists(log) && engine.IsRunning(timedJob.Id), "real Robocopy started with an exclusively locked source file");
        var timed = await pending.WaitAsync(TimeSpan.FromSeconds(85));
        Check(timed.Result == "超时" && timed.Mode == "每日" && timed.ExitCode == null && timed.Ended != null &&
            timer.Elapsed >= TimeSpan.FromSeconds(59) && !engine.IsRunning(timedJob.Id), "deadline ends a blocked scheduled copy");
        using var releasedLog = File.Open(log, FileMode.Open, FileAccess.Read, FileShare.None);
        Check(store.Runs(timedJob.Id).Single().Result == "超时" && timed.Notification == "Bark 已接收" &&
            messages.Last().Contains("超时"), "timeout is saved and routed to failure notifications");
    }
    var retry = await engine.Run(timedJob, false, false, CopyEngine.ManualKey());
    Check(retry.Result == "成功" && File.ReadAllText(Path.Combine(timedJob.Destination, "blocked.txt")) == "locked until after timeout",
        "task can run again after its timeout");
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
