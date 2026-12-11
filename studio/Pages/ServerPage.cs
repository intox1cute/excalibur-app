using Avalonia;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace ExcaliburStudio;

public sealed class ServerPage : UserControl
{
    readonly EngineKit engine;
    readonly Func<string?> game;
    readonly Func<Release?> release;
    readonly TextBlock hostValue = new(), hostSub = new();
    readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 8, 0, 0) };
    readonly ProgressBar download = new() { Height = 5, Minimum = 0, Maximum = 1, IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };
    readonly LogView log = new() { Margin = new Thickness(0, 4, 0, 0) };
    readonly TextBlock logHead = new() { Text = Localization.Text("SERVER LOG"), FontSize = 11, LetterSpacing = 1.5, FontWeight = FontWeight.SemiBold, Foreground = Look.Brush(Look.Dim), Margin = new Thickness(0, 6, 0, 0) };
    readonly FileTail tail = new();
    readonly Grid addresses = new() { ColumnDefinitions = new ColumnDefinitions("130,Auto,Auto"), RowSpacing = 4, Margin = new Thickness(0, 4, 0, 0) };
    readonly ContentControl settings = new();
    readonly StackPanel sectionBar = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    readonly DockPanel body = new();
    ServerTools? tools;
    string section = "console";
    (bool Running, bool Ready)? toolsState;
    DateTime addressesAt = DateTime.MinValue;
    DateTime forceArmedUntil = DateTime.MinValue;
    string? forceNote;
    bool busy;

    public ServerPage(EngineKit engine, Func<string?> game, Func<Release?> release, Func<string, Task> launchPreview)
    {
        this.engine = engine;
        this.game = game;
        this.release = release;
        var card = Look.Card(Localization.Text("Your server"), Look.Server, hostValue, hostSub, new StackPanel { Children = { addresses, download, buttons } });
        var top = new StackPanel
        {
            Spacing = 16, MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12),
            Children = { new TextBlock { Text = Localization.Text("Server"), FontSize = 30, FontWeight = FontWeight.Bold, Foreground = Look.Brush(Look.Text) }, card,
                new Expander { Header = Localization.Text("Game updates (developer)"), Content = new GameUpdatePanel(engine, game, launchPreview) }, sectionBar },
        };
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel { Children = { top, body } };
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => { Refresh(); ShowLog(); });
        AttachedToVisualTree += (_, _) => { timer.Start(); Refresh(); ShowLog(); };
        DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    void ShowSection(string key)
    {
        section = key;
        sectionBar.Children.Clear();
        foreach (var (k, name, icon) in ServerTools.Sections)
        {
            var b = Look.Nav(name, icon, () => ShowSection(k));
            b.Padding = new Thickness(12, 6);
            b.Classes.Set("selected", k == section);
            sectionBar.Children.Add(b);
        }
        tools ??= new ServerTools(new ServerToolsHooks(HostedServer.Folder, () => HostedServer.Running, () => HostedServer.ConsoleReady, () => DateTime.Now,
            HostedServer.StopAsync, f => Ui.OpenFile(f), d => Ui.Open(d, create: true), () => engine.Python));
        tools.Show(key);
        toolsState = (HostedServer.Running, HostedServer.ConsoleReady);
        foreach (var c in new Control[] { settings, logHead, log, tools }) (c.Parent as Panel)?.Children.Remove(c);
        body.Children.Clear();
        if (key == "console")
        {
            var head = new StackPanel { Spacing = 10, MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Left, Children = { tools, logHead } };
            DockPanel.SetDock(head, Dock.Top);
            body.Children.Add(head);
            body.Children.Add(log);
        }
        else if (key == "settings")
        {
            var head = new StackPanel { MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12), Children = { settings } };
            DockPanel.SetDock(head, Dock.Top);
            body.Children.Add(head);
            body.Children.Add(tools);
        }
        else body.Children.Add(tools);
    }

    void Refresh()
    {
        if (busy) return;
        buttons.Children.Clear();
        sectionBar.IsVisible = body.IsVisible = HostedServer.Downloaded;
        if (!HostedServer.Downloaded) settings.Content = null;
        else if (settings.Content == null) settings.Content = SettingsCard();
        if (HostedServer.Downloaded && tools == null) ShowSection(section);
        else if (tools != null && toolsState != (HostedServer.Running, HostedServer.ConsoleReady))
        {
            toolsState = (HostedServer.Running, HostedServer.ConsoleReady);
            tools.Rebuild();
        }
        if (!HostedServer.Downloaded)
        {
            hostValue.Text = Localization.Text("Not installed");
            hostSub.Text = engine.Python == null ? Localization.Text("Install Excalibur first. The server runs on its tools.")
                : release()?.ServerPackage == null ? Localization.Text("Not in this release.") : "";
            var get = Look.Secondary(Localization.Text("Download server"), Look.Download, () => _ = Download());
            get.IsEnabled = release()?.ServerPackage != null && engine.Python != null;
            buttons.Children.Add(get);
            return;
        }
        var running = HostedServer.Running;
        var taken = !running && HostedServer.PortTaken;
        hostValue.Text = running ? Localization.Format($"Running on port {HostedServer.Port}") : taken ? Localization.Format($"Port {HostedServer.Port} is in use") : Localization.Text("Stopped");
        hostSub.Text = taken ? Localization.Text("Another program uses this port.") : "";
        addresses.IsVisible = running;
        if (running && DateTime.Now - addressesAt > TimeSpan.FromMinutes(1)) _ = ShowAddresses();
        if (!running) addressesAt = DateTime.MinValue;
        var newer = HostedServer.UpdateAvailable(release()?.ServerPackage);
        if (newer) hostSub.Text = taken ? Localization.Text("Another program uses this port. A server update is ready.") : Localization.Text("A server update is ready.");
        var stuck = taken || HostedServer.Orphaned;
        if (taken && HostedServer.PortUserNames(HostedServer.Port) is { Length: > 0 } users)
            hostSub.Text = Localization.Format($"Used by {users}.") + (newer ? Localization.Text(" A server update is ready.") : "");
        if (!stuck) forceNote = null;
        if (forceNote != null) hostSub.Text = forceNote;
        if (stuck) buttons.Children.Add(ForceStopButton());
        if (running && newer) buttons.Children.Add(Look.Secondary(Localization.Text("Update"), Look.Refresh, () => _ = Download()));
        if (running) buttons.Children.Add(Look.Secondary(Localization.Text("Stop"), Look.Stop, () => _ = Act(HostedServer.StopAsync)));
        else
        {
            var start = Look.Secondary(Localization.Text("Start"), Look.Play, () => _ = Act(() =>
            {
                HostedServer.Start(engine.Python!);
                if (game() is { } g) EngineKit.AddOwnServer(g);
                return Task.Delay(2500);
            }));
            start.IsEnabled = engine.Python != null && !taken;
            buttons.Children.Add(start);
            if (newer) buttons.Children.Add(Look.Secondary(Localization.Text("Update"), Look.Refresh, () => _ = Download()));
        }
        buttons.Children.Add(Look.Secondary(Localization.Text("Open folder"), Look.Folder, () => Ui.Open(HostedServer.Folder, missing: Localization.Text("The server isn't installed on this PC yet. Download it first."))));
    }

    Control SettingsCard()
    {
        if (!HostedServer.Downloaded) return new Panel { IsVisible = false };
        var name = Field(HostedServer.Setting("server_name") ?? "", Localization.Text("Excalibur server"));
        var port = Field(HostedServer.Port.ToString(), "7910");
        var id = Field(HostedServer.Setting("discord_client_id") ?? "", Localization.Text("Discord application ID"));
        var secret = Field(HostedServer.Setting("discord_client_secret") ?? "", Localization.Text("Discord client secret"));
        secret.PasswordChar = '•';
        var url = Field(HostedServer.Setting("public_url") ?? "", "http://your-address:7911");
        var state = new TextBlock { FontSize = 12, Foreground = Look.Brush(Look.Dim), VerticalAlignment = VerticalAlignment.Center };
        var save = Look.Secondary(Localization.Text("Save"), Look.Check, () => _ = Save());
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*"), RowSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (label, box) in new (string, TextBox)[] { (Localization.Text("Name"), name), ("Port", port), (Localization.Text("Discord app ID"), id), (Localization.Text("Discord secret"), secret), (Localization.Text("Sign-in address"), url) })
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var text = new TextBlock { Text = label, FontSize = 13, Foreground = Look.Brush(Look.Dim), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(text, row);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            grid.Children.Add(text);
            grid.Children.Add(box);
        }
        return Look.Card(Localization.Text("Settings"), Look.Tune, new TextBlock { Text = HostedServer.Setting("server_name") ?? Localization.Text("Excalibur server") },
            new TextBlock(), new StackPanel { Children = { grid, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
                Margin = new Thickness(0, 8, 0, 0), Children = { save, state } } } });

        async Task Save()
        {
            if (!int.TryParse(port.Text, out var p) || p is < 1024 or > 65534) { state.Text = Localization.Text("Use a port from 1024 to 65534."); return; }
            HostedServer.SetSettings(name.Text?.Trim(), p, id.Text?.Trim(), secret.Text?.Trim(), url.Text?.Trim());
            if (game() is { } g) EngineKit.AddOwnServer(g);
            if (HostedServer.Running && engine.Python != null)
            {
                state.Text = Localization.Text("Restarting the server...");
                await HostedServer.StopAsync();
                HostedServer.Start(engine.Python);
                await Task.Delay(2500);
            }
            state.Text = Localization.Text("Saved");
        }
    }

    static TextBox Field(string text, string hint) => new()
    {
        Text = text, PlaceholderText = hint, FontSize = 13, MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Left,
        Background = Look.Brush(Look.Raised), Foreground = Look.Brush(Look.Text), BorderThickness = new Thickness(0),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7),
    };

    async Task ShowAddresses()
    {
        addressesAt = DateTime.Now;
        var list = await HostedServer.AddressesAsync();
        addresses.Children.Clear();
        addresses.RowDefinitions.Clear();
        foreach (var (name, address) in list)
        {
            var row = addresses.RowDefinitions.Count;
            addresses.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var copy = Look.Link(Localization.Text("Copy"), Look.Copy, () => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(address));
            foreach (var (c, column) in new (Control, int)[]
                     {
                         (new TextBlock { Text = name, FontSize = 13, Foreground = Look.Brush(Look.Dim), VerticalAlignment = VerticalAlignment.Center }, 0),
                         (new SelectableTextBlock { Text = address, FontSize = 14, FontFamily = Ui.Mono, Foreground = Look.Brush(Look.Text), VerticalAlignment = VerticalAlignment.Center }, 1),
                         (copy, 2),
                     })
            {
                c.Margin = new Thickness(column == 2 ? 14 : 0, 0, 0, 0);
                Grid.SetRow(c, row);
                Grid.SetColumn(c, column);
                addresses.Children.Add(c);
            }
        }
    }

    async Task Act(Func<Task> work)
    {
        busy = true;
        buttons.IsEnabled = false;
        try { await work(); }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { hostSub.Text = e.Message; }
        busy = false;
        buttons.IsEnabled = true;
        Refresh();
    }

    Button ForceStopButton()
    {
        var port = HostedServer.Port;
        var armed = DateTime.Now < forceArmedUntil;
        return Look.Secondary(armed ? Localization.Format($"Click again to stop {HostedServer.PortUserNames(port)}") : Localization.Format($"Force stop port {port}"), Look.Stop, () =>
        {
            if (DateTime.Now >= forceArmedUntil)
            {
                forceArmedUntil = DateTime.Now.AddSeconds(5);
                Refresh();
                return;
            }
            forceArmedUntil = DateTime.MinValue;
            _ = Act(async () =>
            {
                forceNote = await HostedServer.ForceStopPortAsync(port);
                await Task.Delay(500);
            });
        });
    }

    async Task Download()
    {
        if (release()?.ServerPackage is not { } package) return;
        download.IsVisible = true;
        await Act(async () =>
        {
            await HostedServer.UpdateAsync(package, engine.Python, new Progress<double>(p => download.Value = p));
            if (game() is { } g) EngineKit.AddOwnServer(g);
        });
        download.IsVisible = false;
    }

    void ShowLog()
    {
        if (HostedServer.Downloaded && tail.Read(HostedServer.Log) is { } text) log.SetText(text);
    }
}
