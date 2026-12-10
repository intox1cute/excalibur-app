using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace ExcaliburStudio;

public sealed class LogsPage : UserControl
{
    const string Errors = "bh-errors.txt";
    readonly LogView view = new();
    readonly LogView installLog;
    readonly FileTail tail = new();
    readonly ComboBox runs = Combo(230);
    readonly ComboBox files = Combo(170);
    readonly List<(string Name, string Dir)> runDirs = [(Localization.Text("Last install"), "")];
    readonly string? game;
    readonly Button save;
    readonly TextBlock saved = new() { FontSize = 12, Foreground = Look.Brush(Look.Dim), Margin = new Thickness(0, 0, 0, 10), TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };

    public LogsPage(string? game, LogView installLog)
    {
        this.game = game;
        this.installLog = installLog;
        if (Docs(game) is { } docs) runDirs.AddRange(Sessions(docs));
        if (game != null)
        {
            var engine = EngineKit.EngineDir(game);
            var official = EngineKit.Storage(game, true);
            if (Directory.Exists(official) && Directory.GetFiles(official, "bh-*.txt").Length > 0)
                runDirs.Insert(Math.Min(2, runDirs.Count), (Mark(Localization.Text("Official latest run"), official), official));
            var engineLogs = Path.Combine(engine, "logs");
            if (Directory.Exists(engineLogs)) runDirs.Add((Localization.Text("Engine logs"), engineLogs));
        }
        runs.ItemsSource = runDirs.Select(r => r.Name).ToList();
        runs.SelectionChanged += (_, _) => FillFiles();
        files.SelectionChanged += (_, _) => Show(true);
        save = Look.Secondary(Localization.Text("Save report"), Look.Download, () => _ = SaveReport());
        save.IsVisible = game != null;
        var top = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 10),
            Children = { runs, files, Look.Link(Localization.Text("Folder"), Look.Folder, () => Ui.Open(Dir ?? EngineKit.Home, create: true)), save },
        };
        var heading = new TextBlock { Text = Localization.Text("Logs"), FontSize = 30, FontWeight = Avalonia.Media.FontWeight.Bold, Foreground = Look.Brush(Look.Text), Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(saved, Dock.Top);
        Content = new DockPanel { Children = { heading, top, saved, view } };
        runs.SelectedIndex = runDirs.Count > 1 ? 1 : 0;
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => Show(false));
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    static ComboBox Combo(double width) => new() { MinWidth = width, VerticalAlignment = VerticalAlignment.Center };

    public static string? Docs(string? game) =>
        game == null ? null : EngineKit.GameDocuments(game) is { } docs && Directory.Exists(docs) ? docs : null;

    public static List<(string Name, string Dir)> Sessions(string docs) =>
        DocsLayout.Runs(docs).Select(r => (Mark(r.Label == "latest run" ? Localization.Text("Excalibur latest run") : r.Label, r.Dir), r.Dir)).ToList();

    static string Mark(string name, string dir) => HasErrors(dir) ? name + "   (errors)" : name;

    static bool HasErrors(string dir)
    {
        try
        {
            var path = Path.Combine(dir, Errors);
            if (!File.Exists(path)) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(stream).ReadToEnd().Contains("uncaught error", StringComparison.Ordinal);
        }
        catch (IOException) { return false; }
    }

    string? Dir => runs.SelectedIndex > 0 && runs.SelectedIndex < runDirs.Count ? runDirs[runs.SelectedIndex].Dir : null;

    void FillFiles()
    {
        var names = Dir is { } dir
            ? Readable(dir).Select(Path.GetFileName).OfType<string>()
                .OrderBy(n => n == Errors || n == "boot-official.txt" ? 0 : 1).ThenBy(n => n, StringComparer.Ordinal).ToList()
            : [];
        files.ItemsSource = names;
        files.IsVisible = names.Count > 0;
        files.SelectedIndex = names.Count > 0 ? 0 : -1;
        Show(true);
    }

    static IEnumerable<string> Readable(string dir)
    {
        var run = Directory.GetFiles(dir, "bh-*.txt");
        return run.Length > 0
            ? run.Concat(Directory.GetFiles(dir, "engine.json"))
            : Directory.GetFiles(dir, "*.txt").Concat(Directory.GetFiles(dir, "*.log"));
    }

    async Task SaveReport()
    {
        if (game == null) return;
        save.IsEnabled = false;
        Say("Saving...");
        var name = LogReport.DefaultName();
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name);
            int count;
            try
            {
                count = await Task.Run(() => LogReport.Save(game, path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (await PickZip(name) is not { } picked)
                {
                    Say(Localization.Text("Not saved."));
                    return;
                }
                path = picked;
                count = await Task.Run(() => LogReport.Save(game, path));
            }
            if (count == 0)
            {
                Say(Localization.Text("No logs to save yet. Run the game first."));
                return;
            }
            Say(Localization.Format($"Saved {count} files to {path}."));
            Ui.Reveal(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Say(Localization.Format($"Couldn't save the logs: {e.Message}"));
        }
        finally
        {
            save.IsEnabled = true;
        }
    }

    void Say(string text)
    {
        saved.Text = text;
        saved.IsVisible = true;
    }

    async Task<string?> PickZip(string name)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var picked = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localization.Text("Save logs for a report"),
            SuggestedFileName = name,
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("Zip") { Patterns = ["*.zip"] }],
        });
        return picked?.TryGetLocalPath();
    }

    void Show(bool fresh)
    {
        if (runs.SelectedIndex == 0)
        {
            view.SetText(installLog.Text.Length > 0 ? installLog.Text : Localization.Text("Nothing installed since the app opened."));
            return;
        }
        if (fresh) tail.Reset();
        if (Dir is { } dir && files.SelectedItem is string name && tail.Read(Path.Combine(dir, name)) is { } text) view.SetText(text);
    }
}
