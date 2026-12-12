using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ExcaliburStudio.Render;

namespace ExcaliburStudio;

public static class GameUpdatePreparation
{
    public sealed class ToolReportedFailure : Exception { }
    public static string Reports => Path.Combine(ExcaliburFolders.Build, "Updates");
    static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    public static string? FindEngineRepository()
    {
        var saved = Settings.Load().DeveloperEngineFolder;
        if (ValidRepository(saved)) return saved;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var sibling = Path.Combine(dir.FullName, "excalibur-engine");
            if (ValidRepository(sibling)) return sibling;
        }
        return null;
    }

    public static bool ValidRepository(string? folder) =>
        folder != null && File.Exists(Path.Combine(folder, "tools", "prepare_update.py"));

    public static string? ResumeReport(string? report = null)
    {
        if (!Directory.Exists(Reports)) return report;
        var reports = Directory.EnumerateDirectories(Reports).OrderDescending()
            .Where(p => File.Exists(Path.Combine(p, "protocol.json")) && File.Exists(Path.Combine(p, "tables.json")))
            .ToArray();
        report ??= reports.FirstOrDefault();
        if (report == null || File.Exists(Path.Combine(report, "client-import.json"))) return report;
        var target = (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(report, "protocol.json")))?["steam_sha256"];
        foreach (var candidate in reports)
        {
            var receipt = Path.Combine(candidate, "client-import.json");
            if (target != null && File.Exists(receipt) &&
                (string?)JsonNode.Parse(File.ReadAllText(receipt))?["steam_sha256"] == target &&
                File.Exists(Path.Combine(candidate, "snapshot", "steam.swf")) &&
                File.Exists(Path.Combine(candidate, "tables.json")) &&
                Hash(Path.Combine(candidate, "tables.json")) == Hash(Path.Combine(report, "tables.json")))
                return candidate;
        }
        return report;
    }

    public static string? ReleaseBlocker(string? report, string? repository)
    {
        if (report == null || repository == null) return Localization.Text("Prepare a local report first.");
        try
        {
            var expected = (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(report, "protocol.json")))?["steam_sha256"];
            var versionFile = File.ReadAllText(Path.Combine(repository, "tools", "player_kit.py"));
            var version = Regex.Match(versionFile, "(?m)^VERSION\\s*=\\s*\"([^\"]+)\"").Groups[1].Value;
            if (expected == null || version.Length == 0) return Localization.Text("The report or build version cannot be read.");
            var swf = Path.Combine(repository, "versions", version, "BrawlhallaAir.swf");
            var prepared = Path.Combine(report, "client-import.json");
            if (!File.Exists(prepared) ||
                (string?)JsonNode.Parse(File.ReadAllText(prepared))?["target"] != version ||
                !File.Exists(swf) || Hash(swf) != expected)
                return Localization.Format($"The client still targets {version}. Prepare the client for the Steam build before building or publishing.");
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return Localization.Text("Publishing is locked: ") + e.Message;
        }
    }

    public static bool TablesAlreadyApplied(string report)
    {
        try
        {
            var active = HostedServer.Setting("game_data");
            if (active != null && Directory.Exists(active))
            {
                var marker = Path.Combine(active, "excalibur-update.json");
                if (File.Exists(marker) && (string?)JsonNode.Parse(File.ReadAllText(marker))?["tables_sha256"]
                    == Hash(Path.Combine(report, "tables.json"))) return true;
            }
            var applied = JsonNode.Parse(File.ReadAllText(Path.Combine(report, "applied.json")));
            var folder = (string?)applied?["game_data"];
            return folder != null && Directory.Exists(folder)
                && string.Equals(active, folder, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    public static async Task<string> PrepareAsync(string baseline, string steam, string repository, string python, IProgress<string> progress)
    {
        if (!ValidRepository(repository)) throw new InvalidOperationException(Localization.Text("Choose the excalibur-engine source repository first."));
        if (!GameFinder.IsGame(baseline) || !GameFinder.IsGame(steam))
            throw new InvalidOperationException(Localization.Text("Both the installed Excalibur baseline and Steam game must be available."));
        var report = Path.Combine(Reports, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(report);
        var snapshot = Path.Combine(report, "snapshot");
        Directory.CreateDirectory(snapshot);
        await Task.Run(() =>
        {
            progress.Report(Localization.Text("Reading the installed baseline and Steam patch..."));
            File.Copy(Path.Combine(baseline, "BrawlhallaAir.swf"), Path.Combine(snapshot, "baseline.swf"));
            File.Copy(Path.Combine(steam, "BrawlhallaAir.swf"), Path.Combine(snapshot, "steam.swf"));
            foreach (var archive in new[] { "Game", "Init" })
                File.Copy(Path.Combine(steam, archive + ".swz"), Path.Combine(snapshot, archive + ".swz"));
            foreach (var name in new[] { "Game.swz", "Init.swz" })
                if (Hash(Path.Combine(snapshot, name)) != Hash(Path.Combine(steam, name)))
                    throw new IOException(Localization.Text("Steam changed its game files during analysis. Wait for its download to finish and retry."));
            if (Hash(Path.Combine(snapshot, "steam.swf")) != Hash(Path.Combine(steam, "BrawlhallaAir.swf")))
                throw new IOException(Localization.Text("Steam changed BrawlhallaAir.swf during analysis. Wait for its download to finish and retry."));
            ExtractTables(snapshot, report, progress);
        });
        await RunToolAsync(repository, python, "prepare_update.py",
            ["--old", Path.Combine(snapshot, "baseline.swf"), "--new", Path.Combine(snapshot, "steam.swf"), "--out", report], progress);
        if (!File.Exists(Path.Combine(report, "protocol.json"))) throw new IOException("The analyzer did not produce a protocol report.");
        await File.AppendAllTextAsync(Path.Combine(report, "README.md"),
            "\n## Imported tables\n\nGame/ and Init/ are in tables/. The first archive entry for each table is the active copy, matching the launcher's existing table reader. Additional same-name entries are preserved as .variant2, .variant3, etc. Review season variants before applying. tables.json lists every file and checksum.\n");
        progress.Report(Localization.Text("Ready for review. Open the report before applying the game tables."));
        return report;
    }

    public static Task PublishAsync(string report, string repository, string python, IProgress<string> progress) =>
        RunReleaseToolAsync(repository, python, "publish_update.py", ["--report", report, "--confirm-preview"], progress);

    public enum Step { Unavailable, Prepare, Commit, Build, Preview, Publish, Published }

    public static (Step Next, string Message) ProgressFor(string? report, string? repository, string? steam)
    {
        if (repository == null)
            return (Step.Unavailable, Localization.Text("Choose your excalibur-engine source folder to enable analysis."));
        if (steam == null)
            return (Step.Unavailable, Localization.Text("Select your installed Excalibur baseline and keep Brawlhalla installed in Steam."));
        try
        {
            if (report == null || !SnapshotMatches(report, steam))
                return (Step.Prepare, Localization.Text("Step 1 of 5. Prepare the current Steam update."));
            if (ReleaseBlocker(report, repository) != null)
                return (Step.Prepare, Localization.Text("Step 1 of 5. Preparation is incomplete. Retry the update."));

            JsonNode? Read(string file)
            {
                var path = Path.Combine(report, file);
                return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null;
            }

            var imported = Read("client-import.json");
            var built = Read("client-built.json");
            var release = (string?)built?["release"];
            var currentBuild = !string.IsNullOrEmpty(release) &&
                (string?)built?["swf_sha256"] == (string?)imported?["steam_sha256"];
            if (currentBuild && (string?)Read("published.json")?["release"] == release)
                return (Step.Published, Localization.Format($"All 5 steps complete. Release {release} is already on GitHub."));

            var reviewed = Path.Combine(report, "reviewed.json");
            var committed = JsonNode.DeepEquals(imported, Read("commit-ready.json")) ||
                (File.Exists(reviewed) && File.GetLastWriteTimeUtc(reviewed) >= File.GetLastWriteTimeUtc(Path.Combine(report, "client-import.json"))
                    && Read("reviewed.json")?["commits"] is JsonObject { Count: > 0 });
            if (!committed)
                return (Step.Commit, Localization.Text("Step 2 of 5. The latest Steam update is prepared. Review the report and save the changes to Git."));
            var kit = Path.Combine(repository, "build", "player-kit", "kit.json");
            if (!currentBuild || !File.Exists(kit) ||
                (string?)JsonNode.Parse(File.ReadAllText(kit))?["release"] != release)
                return (Step.Build, Localization.Text("Step 3 of 5. Changes saved to Git. Build the client and check startup."));
            var target = Path.Combine(report, "Preview", "Game");
            if (EngineKit.Installed(target) != release ||
                !JsonNode.DeepEquals(built, Read("Preview/Game/excalibur-preview-check.json")) ||
                !(JsonNode.DeepEquals(built, Read("preview-launched.json")) ||
                  JsonNode.DeepEquals(built, Read("Preview/Game/excalibur-match-passed.json"))))
                return (Step.Preview, Localization.Text("Step 4 of 5. Startup checks passed. Test a match online."));
            return (Step.Publish, Localization.Text("Step 5 of 5. Preview launched. Publish to GitHub once you have verified the match."));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return (Step.Unavailable, Localization.Text("Publishing is locked: ") + e.Message);
        }
    }

    static bool SnapshotMatches(string report, string steam)
    {
        foreach (var file in new[] { "BrawlhallaAir.swf", "Game.swz", "Init.swz" })
        {
            var snapshot = Path.Combine(report, "snapshot", file == "BrawlhallaAir.swf" ? "steam.swf" : file);
            if (!File.Exists(snapshot) || Hash(snapshot) != Hash(Path.Combine(steam, file))) return false;
        }
        return true;
    }

    public static Task PrepareClientAsync(string report, string steam, string repository, string python, IProgress<string> progress)
    {
        if (!File.Exists(Path.Combine(repository, "tools", "import_steam_update.py")))
            throw new InvalidOperationException(Localization.Text("Update the engine repository to enable client preparation."));
        return RunToolAsync(repository, python, "import_steam_update.py",
            ["--report", report, "--steam", steam, "--kit", EngineKit.Downloaded], progress);
    }

    public static Task BuildClientAsync(string report, string repository, string python, IProgress<string> progress) =>
        RunReleaseToolAsync(repository, python, "publish_update.py", ["--report", report, "--build-client"], progress);

    public static async Task<string> InstallPreviewAsync(string report, string steam, string repository, string python,
        IProgress<string> progress)
    {
        var target = Path.Combine(report, "Preview", "Game");
        var built = Path.Combine(report, "client-built.json");
        var installed = Path.Combine(target, "excalibur-preview-check.json");
        if (File.Exists(built) && File.Exists(installed))
        {
            var candidate = JsonNode.Parse(await File.ReadAllTextAsync(built));
            if (candidate?["release"]?.GetValue<string>() is { Length: > 0 } release &&
                JsonNode.DeepEquals(candidate, JsonNode.Parse(await File.ReadAllTextAsync(installed))) &&
                EngineKit.Installed(target) == release && GameFiles.SameCore(steam, target) == true &&
                EngineKit.InstalledGameMatches(target, false))
                return target;
        }
        progress.Report(Localization.Text("Copying Steam files for the online test..."));
        await GameCopy.MakeAsync(steam, target, _ => { }, CancellationToken.None);
        await RunToolAsync(repository, python, "publish_update.py", ["--report", report, "--install-preview"], progress);
        return target;
    }

    public static Task CommitReviewedAsync(string report, string repository, string python, IProgress<string> progress) =>
        RunToolAsync(repository, python, "publish_update.py", ["--report", report, "--commit-reviewed"], progress);

    static async Task RunReleaseToolAsync(string repository, string python, string tool, string[] args, IProgress<string> progress)
    {
        var release = await Releases.LatestAsync()
            ?? throw new InvalidOperationException(Localization.Text("Couldn't read the server address from the current Excalibur release."));
        await RunToolAsync(repository, python, tool, args, progress, release.Server);
    }

    static async Task RunToolAsync(string repository, string python, string tool, string[] args, IProgress<string> progress,
        string? releaseServer = null)
    {
        var info = new ProcessStartInfo(python)
        {
            WorkingDirectory = repository, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-u", Path.Combine(repository, "tools", tool) }.Concat(args))
            info.ArgumentList.Add(arg);
        info.Environment["PYTHONUTF8"] = "1";
        EngineKit.LimitBuildWorkers(info);
        if (Releases.AppVersion is { } appVersion) info.Environment["EXCALIBUR_APP_VERSION"] = appVersion;
        if (releaseServer != null) info.Environment["EXCALIBUR_SERVER"] = releaseServer;
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start game update analysis.");
        async Task Read(TextReader reader)
        {
            while (await reader.ReadLineAsync() is { } line) progress.Report(LocalizeToolOutput(line));
        }
        await Task.WhenAll(Read(process.StandardOutput), Read(process.StandardError), process.WaitForExitAsync());
        if (process.ExitCode != 0) throw new ToolReportedFailure();
    }

    static string LocalizeToolOutput(string line)
    {
        foreach (var prefix in new[] { "Release preparation stopped: ", "Client preparation failed: " })
            if (line.StartsWith(prefix, StringComparison.Ordinal))
                return Localization.Text(prefix) + LocalizeToolOutput(line[prefix.Length..]);
        var match = Regex.Match(line, @"^The client still targets ([0-9.]+)\. Prepare the client for the Steam build before building or publishing\.$");
        if (match.Success)
            return Localization.Format($"The client still targets {match.Groups[1].Value}. Prepare the client for the Steam build before building or publishing.");
        return Localization.Text(line);
    }

    static void ExtractTables(string snapshot, string report, IProgress<string> progress)
    {
        var archives = new[] { "Game", "Init" }.ToDictionary(name => name, name => File.ReadAllBytes(Path.Combine(snapshot, name + ".swz")));
        var key = Swz.FindKey(File.ReadAllBytes(Path.Combine(snapshot, "steam.swf")), archives.Values.ToList());
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (archive, bytes) in archives)
        {
            var count = 0;
            var variants = 0;
            foreach (var entry in Swz.Read(bytes, key))
            {
                var text = Encoding.UTF8.GetString(entry).TrimStart('\uFEFF');
                if (GameTables.Name(text) is not { } named) continue;
                if (!Regex.IsMatch(named.Name, @"\A[A-Za-z0-9_.-]+\z") || named.Name is "." or "..")
                    throw new InvalidDataException(Localization.Text("Unsafe game table name in ") + archive);
                var extension = named.Xml ? ".xml" : ".csv";
                var name = named.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? named.Name : named.Name + extension;
                var relative = archive + "/" + name;
                var variant = 1;
                while (files.ContainsKey(relative))
                {
                    variant++;
                    relative = archive + "/" + Path.GetFileNameWithoutExtension(name) + ".variant" + variant + extension;
                }
                if (variant > 1) variants++;
                name = relative.Split('/')[1];
                var path = Path.Combine(report, "tables", archive, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                files.Add(relative, "");
                File.WriteAllText(path, text, new UTF8Encoding(false));
                files[relative] = Hash(path);
                count++;
            }
            if (count == 0) throw new InvalidDataException(archive + ".swz did not contain named tables.");
            progress.Report(Localization.Format($"Extracted {count} {archive} tables, including {variants} same-name variants."));
        }
        File.WriteAllText(Path.Combine(report, "tables.json"), JsonSerializer.Serialize(new
        {
            steam_swf_sha256 = Hash(Path.Combine(snapshot, "steam.swf")), files,
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static async Task ApplyTablesAsync(string report, string python)
    {
        if (TablesAlreadyApplied(report))
            throw new InvalidOperationException(Localization.Text("These game tables are already active on this PC."));
        if (!HostedServer.Downloaded) throw new InvalidOperationException(Localization.Text("Download the server in this launcher first."));
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BH_GAME_DATA")))
            throw new InvalidOperationException(Localization.Text("BH_GAME_DATA overrides the server settings. Update or remove that environment variable before applying tables here."));
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(report, "tables.json")))!.AsObject();
        var protocol = JsonNode.Parse(File.ReadAllText(Path.Combine(report, "protocol.json")))!;
        if ((string?)manifest["steam_swf_sha256"] != (string?)protocol["steam_sha256"])
            throw new InvalidDataException(Localization.Text("The tables and protocol report belong to different game builds."));
        var files = manifest["files"]!.AsObject();
        if (files.Count == 0) throw new InvalidDataException(Localization.Text("No tables were prepared."));
        var target = Path.Combine(HostedServer.Folder, "data", "game-imports", Guid.NewGuid().ToString("N"));
        await Task.Run(() =>
        {
            foreach (var (relative, expected) in files)
            {
                var parts = relative.Split('/');
                if (parts.Length != 2 || parts[0] is not ("Game" or "Init")
                    || !Regex.IsMatch(parts[1], @"\A[A-Za-z0-9_.-]+\z") || parts[1] is "." or "..")
                    throw new InvalidDataException(Localization.Text("Unsafe table path."));
                var source = Path.Combine(report, "tables", parts[0], parts[1]);
                if (Hash(source) != (string?)expected) throw new InvalidDataException(Localization.Text("A prepared table changed after analysis: ") + relative);
                var destination = Path.Combine(target, parts[0], parts[1]);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination);
            }
            JsonFiles.Write(Path.Combine(target, "excalibur-update.json"), new JsonObject
            {
                ["tables_sha256"] = Hash(Path.Combine(report, "tables.json")),
            });
        });
        var restart = HostedServer.Running;
        if (restart)
        {
            var status = await ServerStatus.FetchAsync(HostedServer.Address);
            if (status == null || status.Players != 0)
                throw new InvalidOperationException(Localization.Text("Stop the server or wait for all players to leave before applying game tables."));
            await HostedServer.StopAsync();
            if (HostedServer.Running) throw new InvalidOperationException(Localization.Text("The server did not stop."));
        }
        var configFile = Path.Combine(HostedServer.Folder, "config.local.json");
        try
        {
            var config = File.Exists(configFile)
                ? JsonNode.Parse(File.ReadAllText(configFile))!.AsObject() : new JsonObject();
            var previous = HostedServer.Setting("game_data");
            config["game_data"] = target;
            JsonFiles.Write(configFile, config);
            JsonFiles.Write(Path.Combine(report, "applied.json"), new JsonObject
            {
                ["previous_game_data"] = previous, ["game_data"] = target,
                ["applied_utc"] = DateTime.UtcNow.ToString("O"),
            });
        }
        finally { if (restart) HostedServer.Start(python); }
    }
}
