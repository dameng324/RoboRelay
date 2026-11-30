using System.Text.Json.Serialization;

namespace RoboRelay;

public sealed record SyncJob
{
    // CancelAfter uses a 32-bit millisecond timer on Windows.
    public static decimal MaxRunMinutesLimit => (uint.MaxValue - 1) / 60_000u;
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
    public TimeOnly Time { get; set; } = new(22, 0);
    public bool NotifySuccess { get; set; }
}

public sealed record RunRecord(Guid JobId, string JobName, string Key, string Mode,
    DateTimeOffset Started, string Command)
{
    public DateTimeOffset? Ended { get; init; }
    public int? ExitCode { get; init; }
    public string Result { get; init; } = "执行中";
    public string Detail { get; init; } = "";
    public string Notification { get; init; } = "";
}

public sealed record Preferences(string ProtectedBarkUrl = "", bool KeepAwake = false);

[JsonSerializable(typeof(SyncJob))]
[JsonSerializable(typeof(RunRecord))]
[JsonSerializable(typeof(Preferences))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class AppJson : JsonSerializerContext;
