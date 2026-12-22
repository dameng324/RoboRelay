using System.Text.Json.Serialization;

namespace RoboRelay;

public sealed record DailySlot(TimeOnly Time, int MaxRunMinutes);

public sealed record SyncJob
{
    [JsonConstructor]
    public SyncJob(DailySlot[]? slots = null, TimeOnly? legacyTime = null, int maxRunMinutes = 0)
    {
        MaxRunMinutes = maxRunMinutes;
        Slots = slots ?? [new DailySlot(legacyTime ?? new TimeOnly(22, 0), maxRunMinutes)];
    }

    // Older profiles stored a single daily time and shared the manual limit.
    [JsonPropertyName("Time"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimeOnly? LegacyTime => null;
    public DailySlot[] Slots { get; set; }
    // CancelAfter uses a 32-bit millisecond timer on Windows.
    public static decimal MaxRunMinutesLimit => (uint.MaxValue - 1) / 60_000u;
    public static int ValidateMinutes(decimal minutes)
    {
        if (minutes != decimal.Truncate(minutes) || minutes < 0 || minutes > MaxRunMinutesLimit)
            throw new ArgumentException($"最大执行时间须为 0–{MaxRunMinutesLimit} 之间的整数分钟，0 表示不限时。");
        return (int)minutes;
    }

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public string Destination { get; set; } = "";
    public bool EmptyDirectories { get; set; } = true;
    public bool Restartable { get; set; } = true;
    public bool SkipOlder { get; set; }
    public bool FatTimes { get; set; }
    public int Threads { get; set; } = 8;
    public int Retries { get; set; } = 2;
    public int WaitSeconds { get; set; } = 5;
    public int MaxRunMinutes { get; set; }
    public string ExcludeFiles { get; set; } = "";
    public string ExcludeDirs { get; set; } = "";
    public string AdditionalArguments { get; set; } = "";
    public bool NoFileList { get; set; }
    public bool NoDirectoryList { get; set; }
    public bool Daily { get; set; }
    public bool NotifySuccess { get; set; }
}

public sealed record RunRecord(Guid JobId, string JobName, string Key, string Mode,
    DateTimeOffset Started, string Command)
{
    public DateTimeOffset? Ended { get; init; }
    public int? MaxRunMinutes { get; init; }
    public int? ExitCode { get; init; }
    public string Result { get; init; } = "执行中";
    public string Detail { get; init; } = "";
    public string Notification { get; init; } = "";
}

public sealed record Preferences(string ProtectedBarkUrl = "", bool KeepAwake = false, bool DarkMode = false);

[JsonSerializable(typeof(SyncJob))]
[JsonSerializable(typeof(RunRecord))]
[JsonSerializable(typeof(Preferences))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class AppJson : JsonSerializerContext;
