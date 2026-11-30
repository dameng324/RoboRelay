using System.Diagnostics;

namespace RoboRelay;

public static class CopyCommand
{
    private static readonly HashSet<string> ReservedOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "L", "LOG", "LOG+", "UNILOG", "UNILOG+", "JOB", "SAVE", "REG", "QUIT", "NOSD", "NODD"
    };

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
            if (OptionName(pattern) != null || pattern.Contains('"') || pattern.Any(char.IsControl))
                throw new ArgumentException("排除项须为文件名、路径或通配符，以分号分隔。");
        _ = ParseAdditionalArguments(job.AdditionalArguments);
        return job with { Name = job.Name.Trim(), Source = source, Destination = destination,
            AdditionalArguments = job.AdditionalArguments?.Trim() ?? "" };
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

    private static string? OptionName(string argument)
    {
        if (!argument.StartsWith('/') && !argument.StartsWith('-')) return null;
        var name = argument.TrimStart('/', '-');
        var separator = name.IndexOfAny([':', '=']);
        return separator < 0 ? name : name[..separator];
    }

    private static string[] ParseAdditionalArguments(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return [];
        if (input.Any(ch => char.IsControl(ch) && ch != '\t'))
            throw new ArgumentException("请在同一行输入自定义参数。");

        var quoted = false;
        var backslashes = 0;
        foreach (var ch in input)
        {
            if (ch == '"' && backslashes % 2 == 0) quoted = !quoted;
            backslashes = ch == '\\' ? backslashes + 1 : 0;
        }
        if (quoted) throw new ArgumentException("自定义参数的双引号未闭合。");

        var arguments = WindowsSystem.SplitArguments(input.Trim());
        foreach (var argument in arguments)
        {
            if (string.IsNullOrWhiteSpace(argument) || argument.Contains('"'))
                throw new ArgumentException("自定义参数包含空参数或多余的双引号。");
            if (OptionName(argument) is { } option && ReservedOptions.Contains(option))
                throw new ArgumentException($"自定义参数 {argument} 与 RoboRelay 的执行模式或日志设置冲突。");
        }
        return arguments;
    }

    public static ProcessStartInfo Build(SyncJob job, bool listOnly, string? log)
    {
        var custom = ParseAdditionalArguments(job.AdditionalArguments);
        var options = custom.Select(OptionName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "Robocopy.exe"))
        { UseShellExecute = false, CreateNoWindow = true };
        var args = info.ArgumentList;
        args.Add(job.Source); args.Add(job.Destination);
        // The optional file masks belong immediately after the source and destination.
        var firstOption = 0;
        while (firstOption < custom.Length && OptionName(custom[firstOption]) == null)
            args.Add(custom[firstOption++]);
        if (!options.Overlaps(["E", "S", "MIR"])) args.Add(job.EmptyDirectories ? "/E" : "/S");
        if (!options.Overlaps(["COPY", "COPYALL", "NOCOPY", "SEC"])) args.Add("/COPY:DAT");
        if (!options.Overlaps(["DCOPY", "NODCOPY"])) args.Add("/DCOPY:DAT");
        if (!options.Overlaps(["XJ", "XJD", "XJF"])) args.Add("/XJ");
        if (!options.Overlaps(["NP", "ETA"])) args.Add("/NP");
        if (job.Restartable && !options.Overlaps(["Z", "B", "ZB", "LFSM"])) args.Add("/Z");
        if (job.SkipOlder && !options.Contains("XO")) args.Add("/XO");
        if (job.FatTimes && !options.Contains("FFT")) args.Add("/FFT");
        if (job.NoFileList && !options.Contains("NFL")) args.Add("/NFL");
        if (job.NoDirectoryList && !options.Contains("NDL")) args.Add("/NDL");
        if (!options.Overlaps(["MT", "LFSM", "EFSRAW"])) args.Add($"/MT:{job.Threads}");
        if (!options.Contains("R")) args.Add($"/R:{job.Retries}");
        if (!options.Contains("W")) args.Add($"/W:{job.WaitSeconds}");
        foreach (var (flag, value) in new[] { ("/XF", job.ExcludeFiles), ("/XD", job.ExcludeDirs) })
        {
            var patterns = Patterns(value);
            if (patterns.Length == 0) continue;
            args.Add(flag);
            foreach (var pattern in patterns) args.Add(pattern);
        }
        foreach (var argument in custom.AsSpan(firstOption)) args.Add(argument);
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
