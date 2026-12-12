using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace ExcaliburStudio;

public enum Product { App, Excalibur, Official }

public sealed record Asset(string Name, string Url, long Size, string Sha256);

public sealed record Release(string Name, string Game, string Server, Asset Kit, Asset? ServerPackage, Asset? App,
                             string? SwfSha256 = null, string? GameFiles = null, string? PortCommit = null,
                             IReadOnlyDictionary<string, string>? GameFileList = null,
                             string? MinimumApp = null);

public sealed record OfficialRelease(string Name, Asset Package, string? GameFiles, string? PortCommit,
                                     IReadOnlyDictionary<string, string>? GameFileList = null);

public sealed record AppRelease(string Name, Asset Exe);

public sealed record ReleaseNotes(string Title, string Body, DateTimeOffset? Published, string? Url);

public static class Releases
{
    static string? Metadata(string key) => typeof(Releases).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } v ? v : null;

    public static readonly string? AppVersion = Metadata("AppVersion");

    public static string? Repo(Product product) => Metadata(product + "Repo") ?? Metadata("ReleaseRepo");

    public static string Manifest(Product product) => product.ToString().ToLowerInvariant() + ".json";

    static string? ListUrl(Product product) =>
        Repo(product) is { } repo ? $"https://api.github.com/repos/{repo}/releases?per_page=40" : null;

    public static string? LatestUrl => ListUrl(Product.Excalibur);

    static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ExcaliburApp/1.0");
        return http;
    }

    static readonly bool[] reached = new bool[Enum.GetValues<Product>().Length];

    public static bool Reached(Product product) => reached[(int)product];

    static readonly ReleaseNotes?[] notes = new ReleaseNotes?[Enum.GetValues<Product>().Length];

    public static ReleaseNotes? Notes(Product product) => notes[(int)product];

    static ReleaseNotes NotesOf(JsonObject release) => new(
        (string?)release["name"] is { Length: > 0 } title ? title : (string?)release["tag_name"] ?? "",
        ((string?)release["body"] ?? "").Trim(),
        DateTimeOffset.TryParse((string?)release["published_at"], out var at) ? at : null,
        (string?)release["html_url"] is { } url && url.StartsWith("https://github.com/", StringComparison.Ordinal) ? url : null);

    static readonly string?[] problems = new string?[Enum.GetValues<Product>().Length];
    public static string? Problem(Product product) => problems[(int)product];

    static string Describe(Exception e) => e switch
    {
        TaskCanceledException => "no answer within 15 seconds",
        HttpRequestException { InnerException: { } inner } h when !h.Message.Contains(inner.Message) => $"{h.Message} ({inner.Message})",
        _ => e.Message,
    };
    
    static async Task<string> GetTextAsync(HttpClient http, string url)
    {
        using var answer = await http.GetAsync(url);
        if (answer.IsSuccessStatusCode) return await answer.Content.ReadAsStringAsync();
        var status = $"{(int)answer.StatusCode} {answer.ReasonPhrase}";
        if (answer.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0")
        {
            var reset = answer.Headers.TryGetValues("X-RateLimit-Reset", out var r) && long.TryParse(r.FirstOrDefault(), out var at)
                ? $", it resets at {DateTimeOffset.FromUnixTimeSeconds(at).ToLocalTime():HH:mm}" : "";
            status += Localization.Format($": GitHub's hourly limit for this network is used up{reset}");
        }
        throw new HttpRequestException(status, null, answer.StatusCode);
    }

    static async Task<(JsonNode Manifest, Dictionary<string, string> Urls)?> LatestManifestAsync(Product product)
    {
        if (ListUrl(product) is not { } url) return null;
        reached[(int)product] = false;
        string apiProblem;
        try
        {
            using var http = Client();
            http.Timeout = TimeSpan.FromSeconds(15);
            var answer = JsonNode.Parse(await GetTextAsync(http, url))!;
            reached[(int)product] = true;
            problems[(int)product] = null;
            return await FromListAsync(product, http, answer);
        }
        catch (Exception e) when (!reached[(int)product]
                                  && e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            apiProblem = $"api.github.com: {Describe(e)}";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                      or NullReferenceException or InvalidOperationException or ArgumentException)
        {
            problems[(int)product] = $"read the release list, but not the latest release: {Describe(e)}";
            return null;
        }
        var mirror = MirrorFolder(product);
        var fromMirror = mirror == null ? null : LatestFromMirrorAsync(product, mirror);
        string githubProblem;
        try
        {
            var found = await LatestByDownloadAsync(product, Repo(product)!);
            reached[(int)product] = true;
            problems[(int)product] = $"{apiProblem}; got the latest release from github.com instead";
            return found;
        }
        catch (Exception e) when (Fallible(e))
        {
            githubProblem = $"github.com: {Describe(e)}";
        }
        if (fromMirror == null)
        {
            problems[(int)product] = $"{apiProblem}; {githubProblem}";
            return null;
        }
        var host = new Uri(mirror!).Host;
        try
        {
            var found = await fromMirror;
            reached[(int)product] = true;
            problems[(int)product] = $"{apiProblem}; {githubProblem}; got the latest release from {host} instead";
            return found;
        }
        catch (Exception e) when (Fallible(e))
        {
            problems[(int)product] = $"{apiProblem}; {githubProblem}; {host}: {Describe(e)}";
            return null;
        }
    }

    static bool Fallible(Exception e) => e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
        or InvalidOperationException or ArgumentException or UriFormatException;

    static string? MirrorFolder(Product product) =>
        Metadata("ReleaseMirror") is { } mirror && Repo(product) is { } repo
            ? $"{mirror.TrimEnd('/')}/{repo[(repo.LastIndexOf('/') + 1)..]}/" : null;

    static async Task<(JsonNode Manifest, Dictionary<string, string> Urls)> LatestFromMirrorAsync(Product product, string mirror)
    {
        using var http = Client();
        http.Timeout = TimeSpan.FromSeconds(15);
        var tag = (await GetTextAsync(http, mirror + "latest.txt")).Trim();
        if (tag.Length == 0 || tag[0] == '.' || tag.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
            throw new HttpRequestException("latest.txt doesn't name a release");
        return await FromFolderAsync(http, $"{mirror}{tag}/", Manifest(product));
    }

    static async Task<(JsonNode Manifest, Dictionary<string, string> Urls)> FromFolderAsync(HttpClient http, string folder, string name)
    {
        var manifest = JsonNode.Parse(await GetTextAsync(http, folder + name))!;
        var urls = AssetNames(manifest).Distinct().ToDictionary(asset => asset, asset => folder + Uri.EscapeDataString(asset));
        return (manifest, urls);
    }

    static async Task<(JsonNode Manifest, Dictionary<string, string> Urls)?> FromListAsync(Product product, HttpClient http, JsonNode answer)
    {
        var list = answer is JsonArray array ? array : new JsonArray(answer.DeepClone());
        var names = product == Product.Excalibur ? new[] { Manifest(product), "release.json" } : [Manifest(product)];
        foreach (var release in list.OfType<JsonObject>())
        {
            if ((bool?)release["draft"] == true || (bool?)release["prerelease"] == true) continue;
            var urls = release["assets"]!.AsArray().ToDictionary(a => (string)a!["name"]!, a => (string)a!["browser_download_url"]!);
            if (names.FirstOrDefault(urls.ContainsKey) is not { } name) continue;
            var manifest = JsonNode.Parse(await GetTextAsync(http, urls[name]))!;
            notes[(int)product] = NotesOf(release);
            return (manifest, urls);
        }
        return null;
    }
    static readonly HttpClient redirects = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    static async Task<(JsonNode Manifest, Dictionary<string, string> Urls)?> LatestByDownloadAsync(
        Product product, string repo, string? known = null, bool probe = false)
    {
        using var request = new HttpRequestMessage(probe && product != Product.App ? HttpMethod.Head : HttpMethod.Get,
            $"https://github.com/{repo}/releases/latest/download/{Manifest(product)}" +
            (probe && product == Product.App ? $"?check={DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 5}" : ""));
        if (probe) request.Headers.CacheControl = new() { NoCache = true };
        request.Headers.UserAgent.ParseAdd("ExcaliburApp/1.0");
        string target;
        using (var redirect = await redirects.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
        {
            if (redirect.Headers.Location is not { } location)
                throw new HttpRequestException($"{(int)redirect.StatusCode} {redirect.ReasonPhrase}", null, redirect.StatusCode);
            target = (location.IsAbsoluteUri ? location : new Uri(new Uri("https://github.com/"), location)).AbsoluteUri;
        }
        var expected = $"https://github.com/{repo}/releases/download/";
        if (!target.StartsWith(expected, StringComparison.OrdinalIgnoreCase) || target.IndexOf('/', expected.Length) < 0)
            throw new HttpRequestException($"unexpected redirect to {target}");
        if (probe)
        {
            var tag = target[expected.Length..target.LastIndexOf('/')];
            var prefix = product.ToString().ToLowerInvariant() + "-";
            if (!tag.StartsWith(prefix, StringComparison.Ordinal) || tag.Contains('/') ||
                !target.EndsWith("/" + Manifest(product), StringComparison.Ordinal) ||
                string.CompareOrdinal(tag[prefix.Length..], known) <= 0) return null;
        }
        using var follow = Client();
        follow.Timeout = TimeSpan.FromSeconds(15);
        var cut = target.LastIndexOf('/') + 1;
        return await FromFolderAsync(follow, target[..cut], target[cut..]);
    }

    // Poll the small release redirect, without consuming GitHub API quota or downloading unchanged manifests.
    static async Task<(JsonNode Manifest, Dictionary<string, string> Urls)?> ProbeAsync(Product product, string? known)
    {
        if (Repo(product) is not { } repo) return null;
        try { return await LatestByDownloadAsync(product, repo, known, probe: true); }
        catch (Exception e) when (Fallible(e) || e is IOException or NullReferenceException) { return null; }
    }

    static IEnumerable<string> AssetNames(JsonNode? node) => node switch
    {
        JsonObject o => (o["asset"] is JsonValue v && v.TryGetValue<string>(out var name) ? [name] : Enumerable.Empty<string>())
            .Concat(o.Select(kv => kv.Value).SelectMany(AssetNames)),
        JsonArray a => a.SelectMany(AssetNames),
        _ => [],
    };

    static Asset? Read(JsonNode? node, Dictionary<string, string> urls) =>
        node?["asset"] is { } name && urls.TryGetValue((string)name!, out var u)
            ? new Asset((string)name!, u, (long)node["size"]!, (string)node["sha256"]!) : null;

    static Dictionary<string, string>? FileList(JsonNode? node) =>
        node is JsonObject list ? list.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => (string)kv.Value!) : null;

    public static bool CanInstall(string? current, string? newest, string? minimum) =>
        !string.IsNullOrWhiteSpace(current) && !string.IsNullOrWhiteSpace(newest)
        && string.CompareOrdinal(current, newest) >= 0
        && string.CompareOrdinal(current, minimum) >= 0;

    public static async Task<Release?> LatestAsync(bool probe = false, string? known = null)
    {
        var result = probe ? await ProbeAsync(Product.Excalibur, known) : await LatestManifestAsync(Product.Excalibur);
        if (result is not var (m, urls)) return null;
        try
        {
            var kit = Read(m["client_package"] ?? m, urls);
            return kit == null ? null
                : new Release((string)m["release"]!, (string)m["game"]!, (string)m["server"]!, kit, Read(m["server_package"], urls),
                    Read(m["app"], urls), (string?)m["swf_sha256"], (string?)m["game_files"], (string?)m["port_commit"],
                    FileList(m["game_file_list"]), (string?)m["minimum_app"]);
        }
        catch (Exception e) when (e is NullReferenceException or InvalidOperationException or FormatException) { return null; }
    }

    public static async Task<OfficialRelease?> LatestOfficialAsync()
    {
        if (await LatestManifestAsync(Product.Official) is not var (m, urls)) return null;
        try
        {
            return Read(m, urls) is { } package
                ? new OfficialRelease((string)m["release"]!, package, (string?)m["game_files"], (string?)m["port_commit"],
                    FileList(m["game_file_list"])) : null;
        }
        catch (Exception e) when (e is NullReferenceException or InvalidOperationException or FormatException) { return null; }
    }

    // GitHub's "latest/download" redirect can lag behind the published tag.
    // Check the tag independently, fetching the immutable manifest only on change.
    public static async Task<AppRelease?> ProbeAppTagAsync(string? known)
    {
        if (Repo(Product.App) is not { } repo) return null;
        try
        {
            var root = $"https://github.com/{repo}/releases/";
            using var request = new HttpRequestMessage(HttpMethod.Get,
                root + "latest?check=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 5);
            request.Headers.CacheControl = new() { NoCache = true };
            request.Headers.UserAgent.ParseAdd("ExcaliburApp/1.0");
            using var response = await redirects.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            if (response.Headers.Location is not { } location) return null;
            var url = new Uri(new Uri(root), location).AbsoluteUri;
            var prefix = root + "tag/app-";
            if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            var version = url[prefix.Length..];
            if (!System.Text.RegularExpressions.Regex.IsMatch(version, @"^[0-9]{8}-[0-9]{2}[0-9a-f]{8}$") ||
                string.CompareOrdinal(version, known) <= 0) return null;
            using var http = Client();
            http.Timeout = TimeSpan.FromSeconds(15);
            var (m, urls) = await FromFolderAsync(http, root + "download/app-" + version + "/", Manifest(Product.App));
            return (string?)m["product"] == "app" && (string?)m["release"] == version && Read(m, urls) is { } exe
                ? new AppRelease(version, exe) : null;
        }
        catch (Exception e) when (Fallible(e) || e is IOException or NullReferenceException or FormatException) { return null; }
    }

    public static async Task<AppRelease?> LatestAppAsync(bool probe = false, string? known = null)
    {
        var result = probe ? await ProbeAsync(Product.App, known) : await LatestManifestAsync(Product.App);
        if (result is not var (m, urls)) return null;
        try
        {
            return Read(m, urls) is { } exe ? new AppRelease((string)m["release"]!, exe) : null;
        }
        catch (Exception e) when (e is NullReferenceException or InvalidOperationException or FormatException) { return null; }
    }

    public static async Task DownloadAsync(Asset asset, string file, IProgress<double> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (File.Exists(file) && new FileInfo(file).Length == asset.Size && await HashAsync(file, cancel) == asset.Sha256)
        {
            progress.Report(1);
            return;
        }
        using var http = Client();
        using var answer = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
        answer.EnsureSuccessStatusCode();
        var part = file + ".part";
        await using (var from = await answer.Content.ReadAsStreamAsync(cancel))
        await using (var to = File.Create(part))
        {
            var buffer = new byte[1 << 20];
            long done = 0;
            int n;
            while ((n = await from.ReadAsync(buffer, cancel)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, n), cancel);
                done += n;
                progress.Report(asset.Size > 0 ? (double)done / asset.Size : 0);
            }
        }
        if (new FileInfo(part).Length != asset.Size || await HashAsync(part, cancel) != asset.Sha256)
        {
            File.Delete(part);
            throw new IOException(Localization.Text("The download is damaged. Try again."));
        }
        File.Move(part, file, overwrite: true);
    }

    public static async Task<string> HashAsync(string file, CancellationToken cancel = default)
    {
        await using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancel));
    }
}
