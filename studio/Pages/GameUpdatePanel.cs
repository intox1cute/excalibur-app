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
    readonly Button prepare, apply, choose, open, build, preview, commit, publish;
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
        prepare = StepButton(1, "Prepare local update", Look.Refresh, Prepare);
        commit = StepButton(2, "Commit reviewed sources", Look.Tag, Commit);
        build = StepButton(3, "Build client locally", Look.Refresh, Build);
        preview = StepButton(4, "Test online", Look.Play, Preview);
        publish = StepButton(5, "Publish to GitHub", Look.Tag, Publish);
        apply = Look.Secondary(Localization.Text("Apply game tables locally"), Look.Download, () => _ = Apply());
        choose = Look.Secondary(Localization.Text("Choose engine repository"), Look.Folder, () => _ = ChooseRepository());
        open = Look.Secondary(Localization.Text("Open report"), Look.Logs, () => _ = OpenReport());
        Content = new StackPanel
        {
            Spacing = 9, Margin = new Avalonia.Thickness(0, 8, 0, 8),
            Children =
            {
                status,
                MainWindow.Row(prepare, commit, build),
                MainWindow.Row(preview, publish),
                MainWindow.Row(open, apply), choose, output,
            },
        };
        readinessTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) =>
        {
            if (!busy && IsEffectivelyVisible) Refresh();
        });
        AttachedToVisualTree += (_, _) => readinessTimer.Start();
        DetachedFromVisualTree += (_, _) => readinessTimer.Stop();
        Refresh();
    }

    Button StepButton(int number, string label, string icon, Func<Task> action)
    {
        Button? button = null;
        button = Look.Secondary(Localization.Format($"{number}. {Localization.Text(label)}"), icon, () =>
        {
            Refresh();
            if (button?.IsEnabled == true) _ = action();
        });
        return button;
    }

    void Refresh()
    {
        repository = GameUpdatePreparation.FindEngineRepository() ?? repository;
        choose.IsVisible = repository == null;
        choose.IsEnabled = !busy;
        open.IsEnabled = !busy && report != null;
        var step = GameUpdatePreparation.Step.Unavailable;
        if (!busy)
        {
            var state = GameUpdatePreparation.ProgressFor(report, repository, GameFinder.SteamInstall());
            step = state.Next;
            status.Text = state.Message;
        }
        prepare.IsEnabled = step == GameUpdatePreparation.Step.Prepare;
        commit.IsEnabled = step == GameUpdatePreparation.Step.Commit;
        build.IsEnabled = step == GameUpdatePreparation.Step.Build;
        preview.IsEnabled = (step is GameUpdatePreparation.Step.Preview or GameUpdatePreparation.Step.Publish)
            && !GameFinder.GameRunning();
        publish.IsEnabled = step == GameUpdatePreparation.Step.Publish;
        apply.IsEnabled = step >= GameUpdatePreparation.Step.Commit && report != null &&
            !GameUpdatePreparation.TablesAlreadyApplied(report);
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
        busy = true; output.Text = "";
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
            var executable = Path.Combine(target, "Brawlhalla.exe");
            foreach (var process in System.Diagnostics.Process.GetProcessesByName("Brawlhalla"))
            {
                using (process)
                {
                    if (!string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase)) continue;
                    File.Copy(Path.Combine(target, "excalibur-preview-check.json"), Path.Combine(report, "preview-launched.json"), true);
                    break;
                }
            }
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
            File.Copy(Path.Combine(report, "client-import.json"), Path.Combine(report, "commit-ready.json"), true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { output.Text += e.Message + Environment.NewLine; }
        catch (GameUpdatePreparation.ToolReportedFailure) { }
        finally { busy = false; Refresh(); }
    }

}
