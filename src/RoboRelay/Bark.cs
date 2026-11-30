using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RoboRelay;

internal sealed record BarkMessage(string device_key, string title, string body, string group = "RoboRelay");
[JsonSerializable(typeof(BarkMessage))]
internal partial class BarkJson : JsonSerializerContext;

public static class Bark
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(12) };

    private static (Uri Endpoint, string Key) Parse(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) ||
            !(url.Scheme == "https" || (url.Scheme == "http" && url.IsLoopback)) ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            url.AbsolutePath.Trim('/').Length == 0)
            throw new ArgumentException("请输入完整 Bark 设备地址，例如 https://api.day.app/设备密钥。");
        var path = url.AbsolutePath.TrimEnd('/');
        var slash = path.LastIndexOf('/');
        var key = Uri.UnescapeDataString(path[(slash + 1)..]);
        if (key.Contains('/') || key.Any(char.IsControl)) throw new ArgumentException("Bark 设备地址无效。");
        return (new Uri(url.GetLeftPart(UriPartial.Authority) + path[..(slash + 1)] + "push"), key);
    }

    public static string Protect(string value)
    {
        value = value.Trim();
        if (value.Length == 0) return "";
        Parse(value);
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    public static string Reveal(string encrypted) => encrypted.Length == 0 ? "" :
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted), null, DataProtectionScope.CurrentUser));

    public static async Task Send(string encrypted, string title, string body)
    {
        var (endpoint, key) = Parse(Reveal(encrypted));
        using var response = await Client.PostAsJsonAsync(endpoint, new BarkMessage(key, title, body), BarkJson.Default.BarkMessage);
        if (!response.IsSuccessStatusCode) throw new IOException($"Bark HTTP {(int)response.StatusCode}");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        if (!json.RootElement.TryGetProperty("code", out var code) || code.GetInt32() != 200)
            throw new IOException("Bark 服务未确认接收。");
    }
}
