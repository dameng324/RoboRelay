using System.Diagnostics;

namespace RoboRelay;

public static class CopyCommand
{
    public static SyncJob Validate(SyncJob job)
    {
        if (string.IsNullOrWhiteSpace(job.Name)) throw new ArgumentException("请输入任务名称。");
        var source = DirectoryPath(job.Source);
        var destination = DirectoryPath(job.Destination);
        RejectOverlap(source, destination);
        if (job.MaxRunMinutes < 0 || job.MaxRunMinutes > SyncJob.MaxRunMinutesLimit)
            throw new ArgumentException($"最大执行时间须为 0–{SyncJob.MaxRunMinutesLimit} 分钟，0 表示不限时。");
        if (job.Threads is < 1 or > 128 || job.Retries is < 0 or > 100 || job.WaitSeconds is < 0 or > 3600)
            throw new ArgumentException("线程数须为 1–128，重试次数 0–100，重试间隔 0–3600 秒。");
        foreach (var pattern in Patterns(job.ExcludeFiles).Concat(Patterns(job.ExcludeDirs)))
            if (pattern.StartsWith('/') || pattern.Contains('"') || pattern.Any(char.IsControl))
                throw new ArgumentException("排除项须为文件名、路径或通配符，以分号分隔。");
        return job with { Name = job.Name.Trim(), Source = source, Destination = destination };
    }

    internal static void RejectOverlap(string source, string destination)
    {
        var a = Path.TrimEndingDirectorySeparator(source).TrimEnd('\\') + "\\";
        var b = Path.TrimEndingDirectorySeparator(destination).TrimEnd('\\') + "\\";
        if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("源目录与目标目录必须不同，且不能互相包含。");
    }

    private static string DirectoryPath(string input)
    {
        var path = input.Trim().Replace('/', '\\');
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\") ||
            path.IndexOfAny(['"', '*', '?', '<', '>', '|']) >= 0 || path.Any(char.IsControl) ||
            path.IndexOf(':', 2) >= 0)
            throw new ArgumentException(@"请输入绝对目录，例如 D:\Archive 或 \\server\share\folder。");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith(@"\\") && full.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2)
            throw new ArgumentException("UNC 路径需要服务器名和共享名。");
        return full;
    }

    private static string[] Patterns(string value) =>
        value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static ProcessStartInfo Build(SyncJob job, bool listOnly, string? log)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "Robocopy.exe"))
        { UseShellExecute = false, CreateNoWindow = true };
        var args = info.ArgumentList;
        args.Add(job.Source); args.Add(job.Destination);
        args.Add(job.EmptyDirectories ? "/E" : "/S");
        args.Add("/COPY:DAT"); args.Add("/DCOPY:DAT"); args.Add("/XJ"); args.Add("/NP");
        if (job.Restartable) args.Add("/Z");
        if (job.SkipOlder) args.Add("/XO");
        if (job.FatTimes) args.Add("/FFT");
        args.Add($"/MT:{job.Threads}"); args.Add($"/R:{job.Retries}"); args.Add($"/W:{job.WaitSeconds}");
        foreach (var (flag, value) in new[] { ("/XF", job.ExcludeFiles), ("/XD", job.ExcludeDirs) })
        {
            var patterns = Patterns(value);
            if (patterns.Length == 0) continue;
            args.Add(flag);
            foreach (var pattern in patterns) args.Add(pattern);
        }
        if (listOnly) args.Add("/L");
        if (log != null) args.Add("/UNILOG:" + log);
        return info;
    }

    public static string Display(ProcessStartInfo info) =>
        "Robocopy.exe " + string.Join(" ", info.ArgumentList.Select(Quote));

    // Windows argument quoting doubles trailing backslashes before a closing quote.
    private static string Quote(string value)
    {
        if (!value.StartsWith('/') || value.Any(char.IsWhiteSpace) || value.IndexOfAny(['&', '|', '(', ')', '^']) >= 0)
            return "\"" + value + new string('\\', value.Length - value.TrimEnd('\\').Length) + "\"";
        return value;
    }
}
