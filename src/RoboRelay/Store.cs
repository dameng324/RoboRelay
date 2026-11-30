using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace RoboRelay;

public sealed class Store
{
    public string Root { get; }
    private string Jobs => Path.Combine(Root, "jobs");
    private string History => Path.Combine(Root, "history");

    public Store(string root)
    {
        Root = root;
        Directory.CreateDirectory(Jobs);
        Directory.CreateDirectory(History);
    }

    private static T Read<T>(string path, JsonTypeInfo<T> type)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return JsonSerializer.Deserialize(stream, type) ?? throw new InvalidDataException($"文件无内容：{path}");
    }

    private static void Write<T>(string path, T value, JsonTypeInfo<T> type, bool replace = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, type);
                stream.Flush(true);
            }
            File.Move(temp, path, replace);
        }
        finally { File.Delete(temp); }
    }

    public List<SyncJob> LoadJobs() => Directory.GetFiles(Jobs, "*.json")
        .Select(p => Read(p, AppJson.Default.SyncJob)).OrderBy(j => j.Name).ToList();

    private string JobPath(Guid id) => Path.Combine(Jobs, id.ToString("N") + ".json");
    public void Save(SyncJob job) => Write(JobPath(job.Id), job, AppJson.Default.SyncJob);
    public void Delete(Guid id) => File.Delete(JobPath(id));

    private string RunFolder(Guid id) => Path.Combine(History, id.ToString("N"));
    private string RunPath(Guid id, string key) => Path.Combine(RunFolder(id), key + ".json");
    public string Log(Guid id, string key) => Path.Combine(RunFolder(id), key + ".log");
    public static string DailyKey(DateOnly day) => $"daily-{day:yyyyMMdd}";
    public bool HasDaily(Guid id, DateOnly day) => File.Exists(RunPath(id, DailyKey(day)));
    public void Record(RunRecord run, bool replace = true) =>
        Write(RunPath(run.JobId, run.Key), run, AppJson.Default.RunRecord, replace);
    public IEnumerable<RunRecord> Runs(Guid? id = null)
    {
        var folder = id.HasValue ? RunFolder(id.Value) : History;
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories)
            .Select(p => Read(p, AppJson.Default.RunRecord)).OrderByDescending(r => r.Started);
    }

    public Preferences Settings => File.Exists(Path.Combine(Root, "settings.json"))
        ? Read(Path.Combine(Root, "settings.json"), AppJson.Default.Preferences) : new();
    public void SaveSettings(Preferences settings) =>
        Write(Path.Combine(Root, "settings.json"), settings, AppJson.Default.Preferences);

    public void Recover()
    {
        foreach (var run in Runs().Where(r => r.Ended == null))
            Record(run with { Ended = DateTimeOffset.Now, Result = "中断", Detail = "上次程序退出时未记录最终结果，请检查日志。" });
    }
}
