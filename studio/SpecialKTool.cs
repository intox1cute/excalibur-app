using System.Security.Cryptography;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using SharpCompress.Archives;

namespace ExcaliburStudio;

public sealed record SpecialKAsset(string Tag, string Name, string Url, long Size, string? Sha256);

public static class SpecialKTool
{
    public const string Repo = "SpecialKO/SpecialK";
    public const string DllName = "SpecialK64.dll";

    static string LatestUrl => $"https://api.github.com/repos/{Repo}/releases/latest";

    public static string Folder => Path.Combine(ExcaliburFolders.Home, "SpecialK");
    public static string Dll => Path.Combine(Folder, DllName);
    static string VersionFile => Path.Combine(Folder, "version.txt");

    public static bool Installed => File.Exists(Dll);

    public static bool Busy { get; private set; }
    static SpecialKAsset? latest;
    static DateTime checkedAt;

    public static bool UpToDate(SpecialKAsset asset) =>
        Installed && asset.Tag.Length > 0 && string.Equals(asset.Tag, Version(), StringComparison.OrdinalIgnoreCase);

    public static async Task<SpecialKAsset> LatestAsync()
    {
        if (latest is { } cached && DateTime.UtcNow - checkedAt < TimeSpan.FromMinutes(10)) return cached;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ExcaliburApp/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        var release = JsonNode.Parse(await http.GetStringAsync(LatestUrl));
        var asset = Pick(release) ?? throw new InvalidOperationException(Localization.Text("Its latest release has no download I can use."));
        latest = asset;
        checkedAt = DateTime.UtcNow;
        return asset;
    }

    [DllImport("kernel32.dll", EntryPoint = "WritePrivateProfileStringW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WriteProfile(string section, string key, string value, string file);

    public static void ApplyFrameRate(string game, int fps)
    {
        if (!OperatingSystem.IsWindows()) return;
        var profile = Path.GetFullPath(Path.Combine(game, "dxgi.ini"));
        void Write(string section, string key, string value)
        {
            if (!WriteProfile(section, key, value, profile)) throw new Win32Exception();
        }
        // Special K also has an automatic cap. The launcher owns the foreground limit.
        Write("Render.DXGI", "AutoLowLatency", "false");
        Write("Render.FrameRate", "IgnoreEnvironmentVars", "true");
        Write("Render.FrameRate", "TargetFPS", Math.Max(fps, 0).ToString(CultureInfo.InvariantCulture));
    }

    public static string? Version()
    {
        try { return File.Exists(VersionFile) && File.ReadAllText(VersionFile).Trim() is { Length: > 0 } v ? v : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static SpecialKAsset? Pick(JsonNode? release)
    {
        if (release?["assets"] is not JsonArray assets) return null;
        var tag = release["tag_name"] is JsonValue t && t.TryGetValue<string>(out var s) ? s : "";
        SpecialKAsset? best = null;
        foreach (var a in assets)
        {
            if (a?["name"] is not JsonValue n || !n.TryGetValue<string>(out var name)) continue;
            if (a["browser_download_url"] is not JsonValue u || !u.TryGetValue<string>(out var url)) continue;
            if (!url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.Ordinal)) continue;
            if (!name.StartsWith("SpecialK", StringComparison.OrdinalIgnoreCase)) continue;
            if (Path.GetExtension(name).ToLowerInvariant() is not (".7z" or ".zip")) continue;
            var size = a["size"] is JsonValue z && z.TryGetValue<long>(out var bytes) ? bytes : 0;
            var sha = a["digest"] is JsonValue d && d.TryGetValue<string>(out var digest) && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? digest[7..].ToLowerInvariant() : null;
            var found = new SpecialKAsset(tag, name, url, size, sha);
            if (best == null || string.Equals(name, "SpecialK.7z", StringComparison.OrdinalIgnoreCase)) best = found;
        }
        return best;
    }

    public static string? Extract(string archive, string dll)
    {
        using var opened = ArchiveFactory.OpenArchive(archive);
        var entry = opened.Entries
            .Where(e => !e.IsDirectory && e.Key is { } key && string.Equals(Path.GetFileName(key.Replace('\\', '/')), DllName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Key!.Length)
            .FirstOrDefault();
        if (entry == null) return $"{DllName} isn't in {Path.GetFileName(archive)}.";
        Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        var part = dll + ".part";
        using (var input = entry.OpenEntryStream())
        using (var output = File.Create(part))
            input.CopyTo(output);
        File.Move(part, dll, overwrite: true);
        return null;
    }

    public static async Task<string?> DownloadAsync()
    {
        if (Busy) return Localization.Text("It's already downloading.");
        Busy = true;
        string? archive = null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ExcaliburApp/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var asset = await LatestAsync();
            if (UpToDate(asset)) return null;
            Directory.CreateDirectory(ExcaliburFolders.Downloads);
            archive = Path.Combine(ExcaliburFolders.Downloads, asset.Name);
            using (var answer = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead))
            {
                answer.EnsureSuccessStatusCode();
                await using var input = await answer.Content.ReadAsStreamAsync();
                await using var output = File.Create(archive);
                await input.CopyToAsync(output);
            }
            if (asset.Size > 0 && new FileInfo(archive).Length != asset.Size) return Localization.Text("The download was cut short. Try again.");
            if (asset.Sha256 != null)
            {
                await using var check = File.OpenRead(archive);
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(check)) != asset.Sha256) return Localization.Text("The download doesn't match GitHub's checksum. Try again.");
            }
            if (await Task.Run(() => Extract(archive, Dll)) is { } why) return why;
            File.WriteAllText(VersionFile, asset.Tag);
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException
                                      or System.Text.Json.JsonException or InvalidOperationException or NotSupportedException
                                      or SharpCompress.Common.ExtractionException or SharpCompress.Common.ArchiveException)
        {
            return e is TaskCanceledException ? Localization.Text("GitHub didn't answer in time.") : e.Message;
        }
        finally
        {
            if (archive != null)
                try { File.Delete(archive); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Busy = false;
        }
    }
}
