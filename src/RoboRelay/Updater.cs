using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace RoboRelay;

public sealed record ReleasePackage(Version Version, string Name, Uri Url, long Bytes, string Sha256);

public static class Updater
{
    public const string Repository = "dameng324/RoboRelay";
    public static Version Current { get; } = Version.Parse(typeof(Updater).Assembly.GetName().Version!.ToString(3));
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };

    static Updater() => Client.DefaultRequestHeaders.UserAgent.ParseAdd($"RoboRelay/{Current}");

    public static async Task<ReleasePackage?> Check()
    {
        using var response = await Client.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        return Select(json.RootElement, Current);
    }

    public static ReleasePackage? Select(JsonElement release, Version current)
    {
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version))
            throw new InvalidDataException("无法识别发布版本。");
        if (version <= current) return null;
        var name = $"RoboRelay-{version}-win-x64-setup.exe";
        var expected = $"https://github.com/{Repository}/releases/download/{tag}/{name}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name ||
                asset.GetProperty("browser_download_url").GetString() != expected) continue;
            var digest = asset.GetProperty("digest").GetString() ?? "";
            var size = asset.GetProperty("size").GetInt64();
            if (size <= 0 || !digest.StartsWith("sha256:") || digest.Length != 71 || !digest[7..].All(Uri.IsHexDigit))
                throw new InvalidDataException("发布缺少有效的安装包校验信息。");
            return new(version, name, new Uri(expected), size, digest[7..]);
        }
        throw new InvalidDataException("该版本缺少 Windows x64 安装包。");
    }

    public static async Task<string> Download(ReleasePackage package, string folder)
    {
        var directory = Directory.CreateDirectory(Path.Combine(folder, Guid.NewGuid().ToString("N")));
        var path = Path.Combine(directory.FullName, package.Name);
        try
        {
            using var response = await Client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            await using var data = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            await data.CopyToAsync(file, timeout.Token);
            if (file.Length != package.Bytes) throw new InvalidDataException("安装包大小不匹配。");
            file.Position = 0;
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, timeout.Token));
            if (!hash.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包 SHA-256 校验失败。");
            return path;
        }
        catch { File.Delete(path); throw; }
    }
}
