using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace ExcaliburStudio;

public sealed class GameUpdatePanel : UserControl
{
    readonly EngineKit engine;
    readonly Func<string?> game;
    readonly Func<string, Task> launchPreview;
    readonly Button prepare, prepareClient, apply, choose, open, build, preview, commit, publish;
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Brush(Look.Dim), MaxWidth = 760 };
    readonly TextBox output = new() { IsReadOnly = true, AcceptsReturn = true, Height = 125, TextWrapping = TextWrapping.Wrap };
    readonly DispatcherTimer readinessTimer;
    string? repository = GameUpdatePreparation.FindEngineRepository();
    string? report;
    bool busy;

    public GameUpdatePanel(EngineKit engine, Func<string?> game, Func<string, Task> launchPreview)
    {
        this.engine = engine;
        this.game = game;
        this.launchPreview = launchPreview;
        report = GameUpdatePreparation.ResumeReport();
        prepare = Look.Secondary(Localization.Text("Prepare local update"), Look.Refresh, () => _ = Prepare());
        prepareClient = Look.Secondary(Localization.Text("Prepare Steam client"), Look.Refresh, () => _ = PrepareClient());
        apply = Look.Secondary(Localization.Text("Apply game tables locally"), Look.Download, () => _ = Apply());
        build = Look.Secondary(Localization.Text("Build client locally"), Look.Refresh, () => _ = Build());
        preview = Look.Secondary(Localization.Text("Test online"), Look.Play, () => _ = Preview());
        commit = Look.Secondary(Localization.Text("Commit reviewed sources"), Look.Tag, () => _ = Commit());
        publish = Look.Secondary(Localization.Text("Publish to GitHub"), Look.Tag, () => _ = Publish());
        choose = Look.Secondary(Localization.Text("Choose engine repository"), Look.Folder, () => _ = ChooseRepository());
        open = Look.Secondary(Localization.Text("Open report"), Look.Logs, () => _ = OpenReport());
        Content = new StackPanel
        {
            Spacing = 9, Margin = new Avalonia.Thickness(0, 8, 0, 8),
            Children =
            {
                new TextBlock
                {
                    Text = Localization.Text("Prepare the Steam update and review the protocol report. Commit the changes, build the client, and test it online before publishing to GitHub."),
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 760, Foreground = Look.Brush(Look.Dim),
                },
                MainWindow.Row(prepare, open), MainWindow.Row(prepareClient, build, preview), MainWindow.Row(apply, commit, publish), choose, status, output,
            },
        };
        readinessTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => Refresh());
        AttachedToVisualTree += (_, _) => readinessTimer.Start();
        DetachedFromVisualTree += (_, _) => readinessTimer.Stop();
        Refresh();
    }

    void Refresh()
    {
        repository = GameUpdatePreparation.FindEngineRepository() ?? repository;
        prepare.IsEnabled = !busy && repository != null;
        choose.IsVisible = repository == null;
        choose.IsEnabled = !busy;
        apply.IsEnabled = !busy && report != null && !GameUpdatePreparation.TablesAlreadyApplied(report);
        var blocker = !busy && report != null ? GameUpdatePreparation.ReleaseBlocker(report, repository) : null;
        build.IsEnabled = !busy && report != null && repository != null && blocker == null;
        preview.IsEnabled = build.IsEnabled && report != null && File.Exists(Path.Combine(report, "client-built.json"));
        commit.IsEnabled = !busy && report != null && repository != null && blocker == null;
        publish.IsEnabled = build.IsEnabled && report != null && GameUpdatePreparation.CanPublish(report);
        open.IsEnabled = !busy && report != null;
        prepareClient.IsEnabled = !busy && report != null && repository != null && blocker != null;
        if (!busy && publish.IsEnabled)
            status.Text = Localization.Text("Publish only after testing a match in the preview. You can leave the match early.");
        else if (!busy) status.Text = blocker ?? (report != null ? GameUpdatePreparation.TablesAlreadyApplied(report)
                ? Localization.Text("Local tables applied. Review the report and port the client/server changes before publishing.")
                : Localization.Text("Report ready. Review it and apply the local server tables.")
            : repository == null ? Localization.Text("Choose your excalibur-engine source folder to enable analysis.")
            : Localization.Text("Ready to prepare a local update."));
    }

    async Task OpenReport()
    {
        if (report == null || busy) return;
        var path = Path.Combine(report, "README.md");
        if (!File.Exists(path)) { status.Text = Localization.Text("Report file is missing: ") + path; return; }
        var owner = TopLevel.GetTopLevel(this) as Window;
        var dialog = new Window
        {
            Title = Localization.Text("Excalibur update report"), Width = 820, Height = 650, MinWidth = 480, MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Look.Brush(Look.Panel),
        };
        var body = new TextBox
        {
            Text = await File.ReadAllTextAsync(path), IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
        };
        var buttons = MainWindow.Row(
            Look.Secondary(Localization.Text("Open report folder"), Look.Folder, () => Ui.Open(report)),
            Look.Secondary(Localization.Text("Close"), Look.Stop, () => dialog.Close()));
        DockPanel.SetDock(buttons, Dock.Bottom);
        dialog.Content = new DockPanel
        {
            Margin = new Avalonia.Thickness(18),
            Children = { buttons, body },
        };
        if (owner != null) await dialog.ShowDialog(owner);
        else dialog.Show();
    }

    async Task ChooseRepository()
    {
        if (busy) return;
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (picker == null) return;
        var folders = await picker.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Localization.Text("Excalibur engine source repository") });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
        if (!GameUpdatePreparation.ValidRepository(folder)) { status.Text = Localization.Text("This folder needs tools/prepare_update.py."); return; }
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
            status.Text = Localization.Text("Select your installed Excalibur baseline and keep Brawlhalla installed in Steam.");
            return;
        }
        busy = true; report = null; output.Text = "";
        Refresh();
        try
        {
            report = await GameUpdatePreparation.PrepareAsync(baseline, steam, repository, engine.Python ?? Project.Find().Python,
                new Progress<string>(line => { status.Text = line; output.Text += line + Environment.NewLine; }));
            report = GameUpdatePreparation.ResumeReport(report);
            if (GameUpdatePreparation.ReleaseBlocker(report, repository) != null) await ImportClient(steam);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or SwzException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            output.Text += e.Message + Environment.NewLine;
        }
        catch (GameUpdatePreparation.ToolReportedFailure) { }
        finally { busy = false; Refresh(); }
    }

    async Task ImportClient(string steam)
    {
        await GameUpdatePreparation.PrepareClientAsync(report!, steam, repository!, engine.Python ?? Project.Find().Python,
            new Progress<string>(line => { status.Text = line; output.Text += line + Environment.NewLine; }));
        output.Text += Localization.Text("Steam build imported. Review the protocol report before publishing.") + Environment.NewLine;
    }

    async Task PrepareClient()
    {
        if (busy || report == null || repository == null || GameFinder.SteamInstall() is not { } steam) return;
        busy = true;
        Refresh();
        try { await ImportClient(steam); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception) { output.Text += e.Message + Environment.NewLine; }
        catch (GameUpdatePreparation.ToolReportedFailure) { }
        finally { busy = false; Refresh(); }
    }

    async Task Apply()
    {
        if (busy || report == null) return;
        busy = true; Refresh();
        try
        {
            await GameUpdatePreparation.ApplyTablesAsync(report, engine.Python ?? Project.Find().Python);
            output.Text += Localization.Text("Server game tables applied locally. The previous data folder is retained.") + Environment.NewLine;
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
        catch (GameUpdatePreparation.ToolReportedFailure) { }
        finally { busy = false; Refresh(); }
    }

    async Task Build()
    {
        if (busy || report == null || repository == null) return;
        busy = true; Refresh();
        try
        {
            await GameUpdatePreparation.BuildClientAsync(report, repository, engine.Python ?? Project.Find().Python,
                new Progress<string>(line => { status.Text = line; output.Text += line + Environment.NewLine; }));
            output.Text += Localization.Text("The local client reached the main menu. Test online play before publishing.") + Environment.NewLine;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { output.Text += e.Message + Environment.NewLine; }
        catch (GameUpdatePreparation.ToolReportedFailure) { }
        finally { busy = false; Refresh(); }
    }

    async Task Preview()
    {
        if (busy || report == null || repository == null || GameFinder.GameRunning() || GameFinder.SteamInstall() is not { } steam) return;
        busy = true; Refresh();
        try
        {
            var target = await GameUpdatePreparation.InstallPreviewAsync(report, steam, repository, engine.Python ?? Project.Find().Python,
                new Progress<string>(line => { status.Text = line; output.Text += line + Environment.NewLine; }));
            await launchPreview(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        { output.Text += e.Message + Environment.NewLine; }
        catch (GameUpdatePreparation.ToolReportedFailure) { }
        finally { busy = false; Refresh(); }
    }

    async Task Commit()
    {
        if (busy || report == null || repository == null) return;
        busy = true; Refresh();
        try
        {
            await GameUpdatePreparation.CommitReviewedAsync(report, repository, engine.Python ?? Project.Find().Python,
                new Progress<string>(line => { status.Text = line; output.Text += line + Environment.NewLine; }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { output.Text += e.Message + Environment.NewLine; }
        catch (GameUpdatePreparation.ToolReportedFailure) { }
        finally { busy = false; Refresh(); }
    }

}
