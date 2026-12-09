using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace ExcaliburStudio;

public sealed class GameUpdatePanel : UserControl
{
    readonly EngineKit engine;
    readonly Func<string?> game;
    readonly Button prepare, apply, choose, open, publish;
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Brush(Look.Dim), MaxWidth = 760 };
    readonly TextBox output = new() { IsReadOnly = true, AcceptsReturn = true, Height = 125, TextWrapping = TextWrapping.Wrap };
    string? repository = GameUpdatePreparation.FindEngineRepository();
    string? report;
    bool busy;

    public GameUpdatePanel(EngineKit engine, Func<string?> game)
    {
        this.engine = engine;
        this.game = game;
        if (Directory.Exists(GameUpdatePreparation.Reports))
            report = Directory.EnumerateDirectories(GameUpdatePreparation.Reports).OrderDescending()
                .FirstOrDefault(p => File.Exists(Path.Combine(p, "protocol.json")) && File.Exists(Path.Combine(p, "tables.json")));
        prepare = Look.Secondary("Analyze game update", Look.Refresh, () => _ = Prepare());
        apply = Look.Secondary("Apply game tables", Look.Download, () => _ = Apply());
        publish = Look.Secondary("Build and publish release", Look.Tag, () => _ = Publish());
        choose = Look.Secondary("Choose engine repository", Look.Folder, () => _ = ChooseRepository());
        open = Look.Secondary("Open report", Look.Logs, () => { if (report != null) Ui.OpenFile(Path.Combine(report, "README.md")); });
        Content = new StackPanel
        {
            Spacing = 9, Margin = new Avalonia.Thickness(0, 8, 0, 8),
            Children =
            {
                new TextBlock
                {
                    Text = "Compare the installed Excalibur baseline with Steam's new patch. Review the report, update and commit compatible client/server sources, then build and publish a release for players. Apply game tables updates this launcher's server data.",
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 760, Foreground = Look.Brush(Look.Dim),
                },
                MainWindow.Row(prepare, open), MainWindow.Row(apply, publish), choose, status, output,
            },
        };
        Refresh();
    }

    void Refresh()
    {
        prepare.IsEnabled = !busy && repository != null;
        choose.IsEnabled = !busy;
        apply.IsEnabled = !busy && report != null;
        publish.IsEnabled = !busy && report != null && repository != null;
        open.IsEnabled = report != null;
        if (!busy) status.Text = report != null ? "Report ready. Review it before applying server tables."
            : repository == null ? "Choose your excalibur-engine source folder to enable analysis."
            : "Engine repository: " + repository;
    }

    async Task ChooseRepository()
    {
        if (busy) return;
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (picker == null) return;
        var folders = await picker.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Excalibur engine source repository" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
        if (!GameUpdatePreparation.ValidRepository(folder)) { status.Text = "This folder needs tools/prepare_update.py."; return; }
        repository = folder;
        var settings = Settings.Load();
        settings.DeveloperEngineFolder = folder;
        settings.Save();
        Refresh();
    }

    async Task Prepare()
    {
        if (busy || repository == null) return;
        if (game() is not { } baseline || GameFinder.SteamInstall() is not { } steam)
        {
            status.Text = "Select your installed Excalibur baseline and keep Brawlhalla installed in Steam.";
            return;
        }
        busy = true; report = null; output.Text = "";
        Refresh();
        try
        {
            report = await GameUpdatePreparation.PrepareAsync(baseline, steam, repository, engine.Python ?? Project.Find().Python,
                new Progress<string>(line => { status.Text = line; output.Text += line + Environment.NewLine; }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or SwzException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            output.Text += e.Message + Environment.NewLine;
        }
        finally { busy = false; Refresh(); }
    }

    async Task Apply()
    {
        if (busy || report == null) return;
        busy = true; Refresh();
        try
        {
            await GameUpdatePreparation.ApplyTablesAsync(report, engine.Python ?? Project.Find().Python);
            output.Text += "Server game tables applied. The previous data folder is retained; applied.json records its setting." + Environment.NewLine;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            output.Text += e.Message + Environment.NewLine;
        }
        finally { busy = false; Refresh(); }
    }

    async Task Publish()
    {
        if (busy || report == null || repository == null) return;
        busy = true; Refresh();
        try
        {
            await GameUpdatePreparation.PublishAsync(report, repository, engine.Python ?? Project.Find().Python,
                new Progress<string>(line => { status.Text = line; output.Text += line + Environment.NewLine; }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            output.Text += e.Message + Environment.NewLine;
        }
        finally { busy = false; Refresh(); }
    }

}
