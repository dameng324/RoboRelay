using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace RoboRelay;

public sealed class Store
{
    private const int LogPageBytes = 24 * 1024;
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

    public static async Task<(string Text, long? Next)> ReadLogPage(string path, long offset)
    {
        // /UNILOG writes UTF-16LE; read ahead one code unit to detect more data.
        const int pageBytes = LogPageBytes;
        var buffer = new byte[pageBytes + 2];
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        stream.Position = offset;
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, false).ConfigureAwait(false);
        var count = Math.Min(read, pageBytes);
        if (read > pageBytes)
        {
            // Prefer a line boundary. A very long line may continue on the next page.
            for (var index = count - 2; index >= pageBytes / 2; index -= 2)
            {
                if (buffer[index] != '\n' || buffer[index + 1] != 0) continue;
                count = index + 2;
                break;
            }
            var last = (char)(buffer[count - 2] | (buffer[count - 1] << 8));
            if (char.IsHighSurrogate(last) || last == '\r') count -= 2;
        }
        var text = Encoding.Unicode.GetString(buffer, 0, count);
        if (offset == 0 && text.StartsWith('\uFEFF')) text = text[1..];
        return (text, read > count ? offset + count : null);
    }

    public static async Task<(string Text, bool Trimmed)> ReadLogTail(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        // Take an aligned snapshot while Robocopy is still writing its UTF-16LE log.
        var length = stream.Length & ~1L;
        var offset = Math.Max(0, length - LogPageBytes);
        stream.Position = offset;
        var buffer = new byte[(int)(length - offset)];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, false).ConfigureAwait(false) & ~1;
        var start = 0;
        if (offset > 0 && read >= 2)
        {
            // Drop the cut-off first line when there is a nearby newline.
            var scanLimit = Math.Min(read, 1024);
            while (start < scanLimit && (buffer[start] != '\n' || buffer[start + 1] != 0)) start += 2;
            if (start < scanLimit) start += 2;
            else start = char.IsLowSurrogate((char)(buffer[0] | (buffer[1] << 8))) ? 2 : 0;
        }
        if (read >= start + 2 && char.IsHighSurrogate((char)(buffer[read - 2] | (buffer[read - 1] << 8))))
            read -= 2;
        var text = Encoding.Unicode.GetString(buffer, start, read - start);
        if (offset == 0 && text.StartsWith('\uFEFF')) text = text[1..];
        return (text, offset > 0);
    }

    internal RunRecord ReadRun(Guid id, string key) => Read(RunPath(id, key), AppJson.Default.RunRecord);
    public static string DailyKey(DateTime due) => FormattableString.Invariant($"daily-{due:yyyyMMdd-HHmm}");
    public bool HasDaily(Guid id, DateTime due)
    {
        if (File.Exists(RunPath(id, DailyKey(due)))) return true;
        var legacyKey = FormattableString.Invariant($"daily-{due:yyyyMMdd}");
        if (!File.Exists(RunPath(id, legacyKey))) return false;
        var started = ReadRun(id, legacyKey).Started;
        return started.Hour == due.Hour && started.Minute == due.Minute;
    }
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
