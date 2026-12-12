using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System.Runtime.InteropServices;

namespace ExcaliburStudio;

public sealed class MainWindow : Window
{
    readonly Project project;
    readonly AppState state;
    readonly EngineKit engine;
    readonly ContentControl page = new();
    readonly PageRegistry pages = new();
    readonly Dictionary<string, Button> nav = [];
    string current = "home";
    WindowNotificationManager? notes;

    readonly TextBlock tag = new() { FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White };
    readonly Border tagPill;
    readonly TextBlock title = new() { FontSize = 38, FontWeight = FontWeight.Black, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock detail = new() { FontSize = 15, Foreground = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
    readonly Button main, gear, appUpdate, stop, modeExcalibur, modeOfficial;
    readonly GameSettingsPanel gameSettings;
    readonly InstallProgress progress;
    readonly Control idle;
    readonly TextBlock versionValue = new(), versionSub = new(), gameValue = new(), gameSub = new(), runsValue = new(), runsSub = new();
    readonly HomePage home;

    readonly LogView log = new();
    string? game { get => state.Game; set => state.Game = value; }
    Release? latest { get => state.Latest; set => state.Latest = value; }
    OfficialRelease? latestOfficial { get => state.LatestOfficial; set => state.LatestOfficial = value; }
    AppRelease? latestApp { get => state.LatestApp; set => state.LatestApp = value; }
    string? notifiedApp, autoOfficial;
    readonly Dictionary<Product, string?> loggedProblems = [];
    bool checkedOnline, working, everythingArmed, separateArmed, official;
    CancellationTokenSource? cancel;
    Action mainAction = () => { };
    OnlineService? online;
    OnlinePage? onlinePage;
    readonly TextBlock profileName = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock profileRole = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    readonly EllipseGeometry avatarClip = new() { Center = new Point(16, 16), RadiusX = 16, RadiusY = 16 };
    readonly Image profileAvatar = new() { Width = 32, Height = 32, Stretch = Stretch.UniformToFill };
    string? profileAvatarKey;
    bool startingGame;
    bool checkingReleases, closed;
    bool probingApp, upgradeRequired;
    long lastProbe = -3000;
    long lastAppList = Environment.TickCount64;
    bool probeTag = true;

    readonly LauncherAccess access;
    bool CanShow(string name) => name switch
    {
        "players" => access.Admin,
        "server" or "logs" => access.Owner,
        _ => true,
    };

    public MainWindow(Project project, LauncherAccess access)
    {
        this.access = access;
        this.project = project;
        state = new AppState(project);
        engine = new EngineKit(project);
        Title = "Excalibur";
#if ACCESS_TEST_PROFILE
        Title = "Excalibur · Test member";
#endif
        using (var icon = Avalonia.Platform.AssetLoader.Open(new Uri("avares://Excalibur/Assets/Excalibur.ico")))
            Icon = new WindowIcon(icon);
        Width = SignInScreen.WindowWidth;
        Height = SignInScreen.WindowHeight;
        MinWidth = SignInScreen.WindowMinWidth;
        MinHeight = SignInScreen.WindowMinHeight;
        Background = Look.Brush(Look.Back);
        Look.Apply(Styles);
        detail.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) detail.IsVisible = !string.IsNullOrEmpty(detail.Text); };

        main = Look.Primary(Localization.Text("Install"), Look.Download, () => mainAction());
        gear = RoundButton(Look.Cog);
        ToolTip.SetTip(gear, Localization.Text("Game settings"));
        gear.Click += (_, _) => ToggleGameSettings(true);
        stop =Look.Secondary(Localization.Text("Stop"), Look.Stop, () => cancel?.Cancel());
        appUpdate = Look.Secondary(Localization.Text("App update available"), Look.Download, () => _ = UpdateApp());
        modeExcalibur = ModeButton("Excalibur", false);
        modeOfficial = ModeButton(Localization.Text("Official servers"), true);
        official = !EngineKit.OfficialPaused && project.Settings.Mode != "excalibur";
        if (EngineKit.OfficialPaused && project.Settings.Mode != "excalibur")
        {
            project.Settings.Mode = "excalibur";
            project.Settings.Save();
        }
        modeOfficial.IsVisible = modeExcalibur.IsVisible = !EngineKit.OfficialPaused;
        appUpdate.IsVisible = false;
        appUpdate.HorizontalAlignment = HorizontalAlignment.Right;
        appUpdate.VerticalAlignment = VerticalAlignment.Top;
        progress = new InstallProgress(project.Settings, stop) { IsVisible = false, VerticalAlignment = VerticalAlignment.Bottom };
        tagPill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Look.Icon(Look.Tag, 12, Colors.White), tag } },
        };
        idle = Idle();
        home = new HomePage(appUpdate, idle, progress,
            Look.Card(Localization.Text("Version"), Look.Tag, versionValue, versionSub,
                Look.Link(Localization.Text("What's new"), Look.Logs, () => _ = ShowNotes(official ? Product.Official : Product.Excalibur))),
            Look.Card("Brawlhalla", Look.Folder, gameValue, gameSub, Look.Link(Localization.Text("Open folder"), Look.Folder, () => Ui.Open(game, missing: Localization.Text("Brawlhalla wasn't found. Pick its folder in Settings.")))),
            Look.Card(Localization.Text("Recent runs"), Look.Pulse, runsValue, runsSub, Look.Link(Localization.Text("View logs"), Look.Logs, () => Show("logs"))));
        gameSettings = new GameSettingsPanel(new GameSettings(state),
            new SettingsActions(() => ToggleGameSettings(false), () => _ = Install(fresh: true), MoveEngine, () => working,
                null,
                () => _ = CleanRebuild(), () => official ? latestOfficial != null : latest != null,
                original => _ = SwapLauncher(original), () => Show("logs"), DeleteSeparateNow,
                () => access.Owner, SelectManagedRegion)) { IsVisible = false };
        home.AddOverlay(gameSettings);
        state.Changed += gameSettings.Refresh;
        pages.Add("home", Localization.Text("Home"), Look.Home, () => home)
            .Add("replays", Localization.Text("Replays"), Look.Play, () => new ReplaysPage(new ReplayLibrary(state), state))
            .Add("mods", Localization.Text("Mods"), Look.Wrench, () => new ModsPage(new ModLibrary(state), state))
            .Add("online", Localization.Text("Online"), Look.Pulse, () => onlinePage ??= MakeOnline())
            .Add("server", Localization.Text("Server"), Look.Server, () => new ServerPage(engine, () => game, () => latest, LaunchPreview))
            .Add("logs", Localization.Text("Logs"), Look.Logs, () => new LogsPage(game, log))
            .Add("settings", Localization.Text("Settings"), Look.Tune, () => new SettingsPage(SettingsModel()));
        pages.Add("players", Localization.Text("Players"), Look.Pulse, access.Players);
        foreach (var p in pages.All) nav[p.Key] = Look.Nav(p.Title, p.Icon, () => Show(p.Key));

        Grid.SetColumn(page, 1);
        page.Margin = new Thickness(26, 0, 26, 24);
        var selector = Localization.Selector(this);
        selector.Margin = new Thickness(0, 10, 26, 0);
        Grid.SetColumn(selector, 1);
        Grid.SetRow(page, 1);
        var sidebar = Sidebar();
        Grid.SetRowSpan(sidebar, 2);
        var toast = Toast();
        Grid.SetRowSpan(toast, 2);
        Content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("232,*"), RowDefinitions = new RowDefinitions("50,*"),
            Children = { sidebar, selector, page, toast }
        };

        game = GameFinder.Find(project.Settings);
        if (game != null && !EngineKit.OfficialPaused && project.Settings.Mode == null && EngineKit.Installed(game) != null)
            official = EngineKit.ReadOfficialMode(game);
        PaintModes();
        LoadArt();
        Show("home");
        Refresh();
        AppUpdate.CleanUp();
        Closed += (_, _) => OldVersions.Job.Stop();
        Opened += async (_, _) =>
        {
            notes = new WindowNotificationManager(this) { Position = NotificationPosition.TopRight, MaxItems = 2 };
            await PauseOfficial();
            await MoveEngineOut();
            await CheckOnline();
            if (OldVersions.KeepAll && await OldVersions.EnsurePackAsync() == null && OldVersions.Missing().Count > 0) OldVersions.Job.GetAll();
        };
        var poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        poll.Tick += (_, _) => _ = ProbeUpdates();
        var launcherPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        launcherPoll.Tick += (_, _) => _ = ProbeLauncher();
        launcherPoll.Start();
        Activated += (_, _) => { _ = ProbeLauncher(); _ = ProbeUpdates(); };
        var full = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        full.Tick += (_, _) => { if (!working) _ = CheckOnline(); };
        poll.Start();
        full.Start();
        Closed += (_, _) => { closed = true; poll.Stop(); launcherPoll.Stop(); full.Stop(); };
        ConfigureAccess((Grid)Content);
        new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) =>
        {
            if (working) return;
            if (EngineKit.OfficialPaused && pausedFor != (game ?? "")) _ = PauseOfficial();
            else Refresh();
        }).Start();
        new DispatcherTimer(TimeSpan.FromSeconds(14), DispatcherPriority.Background, (_, _) => home.NextArt()).Start();
    }


    Action? refreshLanguage;
    public void RefreshLanguage() => refreshLanguage?.Invoke();

    void ConfigureAccess(Grid shell)
    {
        var client = access;
        var gate = new SignInScreen(game ?? GameFinder.SteamInstall(), configured: true);
        bool signingIn = false;
        var signInContent = Localization.WithSelector(this, gate, () => !signingIn);
        var status = gate.Status;
        var button = gate.SignIn;
        button.IsVisible = false;
        Content = null;
        refreshLanguage = () =>
        {
            Localization.Refresh(shell);
            Localization.Refresh(signInContent);
            if (Content == shell && !working && !startingGame)
            {
                Show(current);
                Refresh();
            }
        };
        bool busy = false;
        bool? wasAdmin = null;
        async Task Check(bool login)
        {
            if (busy) return;
            busy = true;
            button.IsEnabled = false;
            try
            {
                if (login)
                {
                    signingIn = true;
                    status.Text = Localization.Text("Finish signing in with Discord in your browser.");
                    await client.SignIn();
                }
                else await client.Refresh();
                foreach (var (name, navButton) in nav)
                    navButton.IsVisible = CanShow(name);
                onlinePage?.RefreshAccess();
                if (!CanShow(current)) Show("home");
                else if (client.Admin && wasAdmin != client.Owner && current == "players") Show("players");
                wasAdmin = client.Owner;
                RefreshProfile();
                Content = client.Approved ? shell : signInContent;
                if (client.Approved) Refresh();
                button.IsVisible = client.Account == null;
                status.Text = (string?)client.Account?["status"] switch
                {
                    "pending" => Localization.Text("Thanks. Your request is awaiting review."),
                    "rejected" => Localization.Text("Your request was declined. You can try again if the administrator reopens it."),
                    "banned" => Localization.Text("Access to Excalibur has been suspended."),
                    _ => Localization.Text("Sign in with Discord to request access.")
                };
            }
            catch (Exception)
            {
                Content = signInContent;
                button.IsVisible = client.Account == null;
                status.Text = Localization.Text("Could not confirm access. Check your connection and try again.");
            }
            finally { busy = false; signingIn = false; button.IsEnabled = true; }
        }
        button.Click += async (_, _) => await Check(true);
        Opened += async (_, _) => await Check(false);
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => _ = Check(false));
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    Control Sidebar()
    {
        var word = new TextBlock { Text = "EXCALIBUR", FontSize = 28, FontWeight = FontWeight.Black, LetterSpacing = 4, Foreground = Look.Brush(Look.Accent) };
        var sub = new TextBlock { Text = "for Brawlhalla", FontSize = 12, Foreground = Look.Brush(Look.Dim), Margin = new Thickness(2, 0, 0, 0) };
        var list = new StackPanel { Spacing = 4, Margin = new Thickness(0, 34, 0, 0) };
        foreach (var p in pages.All) list.Children.Add(nav[p.Key]);
        profileAvatar.Clip = avatarClip;
        var avatar = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Look.Brush(Look.Raised), Child = profileAvatar };
        var role = new Border { Padding = new Thickness(5, 3), CornerRadius = new CornerRadius(5), Background = Look.Brush(Look.Raised), VerticalAlignment = VerticalAlignment.Center, Child = profileRole };
        var profile = new Grid { ColumnDefinitions = new ColumnDefinitions("32,*,Auto"), ColumnSpacing = 7, Width = 195,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0), Children = { avatar, profileName, role } };
        Grid.SetColumn(profileName, 1);
        Grid.SetColumn(role, 2);
        Grid.SetRow(profile, 1);
        return new Border
        {
            Background = Look.Brush(Look.Side), Padding = new Thickness(18, 28, 18, 20),
            BorderBrush = Look.Brush(Look.Line), BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { new StackPanel { Children = { word, sub, list } }, profile } },
        };
    }

    void RefreshProfile()
    {
        profileName.Text = (string?)access.Account?["discord_name"];
        ToolTip.SetTip(profileName, profileName.Text);
        profileRole.Text = access.Admin ? Localization.Text("Admin") : Localization.Text("Player");
        profileRole.Foreground = Look.Brush(access.Admin ? Look.Accent : Look.Dim);
        var key = access.AvatarKey;
        if (profileAvatarKey == key) return;
        profileAvatarKey = key;
        (profileAvatar.Source as IDisposable)?.Dispose();
        profileAvatar.Source = null;
        if (key != null) _ = PaintAvatar(key);
    }

    async Task PaintAvatar(string key)
    {
        var bitmap = await access.LoadAvatarAsync();
        if (profileAvatarKey == key)
        {
            profileAvatar.Source = bitmap;
            if (bitmap == null) profileAvatarKey = null;
        }
        else bitmap?.Dispose();
    }

    static Button RoundButton(string icon) => new()
    {
        Classes = { "secondary" }, Background = Look.Brush(Look.Raised), Width = 54, Height = 54,
        CornerRadius = new CornerRadius(27), HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center, Content = Look.Icon(icon, 22, Colors.White),
    };

    void ToggleGameSettings(bool open)
    {
        if (open && current != "home") Show("home");
        gameSettings.IsVisible = open;
        if (open) gameSettings.Open();
    }

    async Task<string?> MoveEngine(string target)
    {
        if (game == null || working) return Localization.Text("Wait for the app to finish what it's doing.");
        if (GameFinder.GameRunning()) return Localization.Text("Close Brawlhalla first.");
        working = true;
        string? failure = null;
        try
        {
            await engine.MoveEngineAsync(game, target, log.Append);
            state.Poll();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            log.Append(e.Message);
            failure = e.Message;
        }
        finally
        {
            working = false;
            Refresh();
        }
        if (failure == null) Notify(Localization.Text("Engine moved"), Localization.Format($"Excalibur's engine is now in {target}. Saves and settings came with it."), NotificationType.Information);
        return failure;
    }

    async Task MoveEngineOut()
    {
        if (working || game == null || engine.Folder == null || !FolderMigration.EngineInGameFolder(game)) return;
        var target = game;
        working = true;
        string? moved = null;
        try
        {
            moved = await FolderMigration.MoveEngineOutAsync(target, GameFinder.GameRunning(), (g, to) => engine.MoveEngineAsync(g, to, log.Append));
            if (moved != null) state.Poll();
        }
        finally
        {
            working = false;
            Refresh();
        }
        if (moved != null)
            Notify(Localization.Text("Excalibur moved out of the game folder"), Localization.Format($"Its engine, saves and Steam's original Brawlhalla.exe are now in {moved}. Only Excalibur's Brawlhalla.exe and the mods folder stay in the game folder."),
                NotificationType.Information);
    }

    Button ModeButton(string text, bool isOfficial)
    {
        var b = new Button
        {
            Padding = new Thickness(16, 7), FontSize = 13, FontWeight = FontWeight.SemiBold, CornerRadius = new CornerRadius(16),
            Foreground = Brushes.White, Content = text,
        };
        b.Click += (_, _) => _ = SetMode(isOfficial);
        return b;
    }

    void PaintModes()
    {
        foreach (var (b, on) in new[] { (modeOfficial, official), (modeExcalibur, !official) })
        {
            b.Background = on ? Look.Bridge() : new SolidColorBrush(Color.FromArgb(110, 0, 0, 0));
            b.Opacity = on ? 1 : 0.8;
        }
    }

    string? pausedFor, pauseFailure;

    async Task PauseOfficial()
    {
        if (!EngineKit.OfficialPaused || working || pausedFor == (game ?? "") || GameFinder.GameRunning()) return;
        var target = game;
        working = true;
        try
        {
            var removed = await Task.Run(() => EngineKit.PauseOfficial(target));
            var onlyOfficial = target != null && EngineKit.EngineInstalled(target) && EngineKit.Installed(target) == null && !GameCopy.IsCopy(target);
            if (onlyOfficial) await engine.RemoveAsync(target!, log.Append);
            pausedFor = target ?? "";
            if (removed)
            {
                log.Append(Localization.Text("Official servers are paused, so Official was removed") + (onlyOfficial ? Localization.Text(" and Brawlhalla is Steam's own game again") : "")
                           + Localization.Text(". Its saves are kept."));
                Notify(Localization.Text("Official servers paused"), onlyOfficial
                    ? Localization.Text("Official servers are paused for now, so Official was removed and Brawlhalla is Steam's own game again. You can install Excalibur any time.")
                    : Localization.Text("Official servers are paused for now, so Official was removed. Excalibur works as usual."), NotificationType.Information);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (e.Message != pauseFailure) log.Append(Localization.Format($"Couldn't remove Official yet: {e.Message}"));
            pauseFailure = e.Message;
        }
        finally
        {
            working = false;
            Refresh();
        }
    }

    async Task SetMode(bool wantOfficial)
    {
        if (wantOfficial == official || working || wantOfficial && EngineKit.OfficialPaused) return;
        if (wantOfficial && !project.Settings.OfficialAccepted)
        {
            if (!await ConfirmOfficial()) return;
            project.Settings.OfficialAccepted = true;
        }
        official = wantOfficial;
        project.Settings.Mode = official ? "official" : "excalibur";
        project.Settings.Save();
        if (game != null) EngineKit.WriteMode(game, official);
        PaintModes();
        Refresh();
    }

    async Task<bool> ConfirmOfficial()
    {
        var accepted = false;
        var dialog = new Window
        {
            Title = Localization.Text("Official servers"), Width = 500, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Look.Brush(Look.Panel),
        };
        var cancelButton = Look.Secondary(Localization.Text("Cancel"), Look.Stop, () => dialog.Close());
        var ok = Look.Secondary(Localization.Text("I understand"), Look.Check, () => { accepted = true; dialog.Close(); });
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(26), Spacing = 14,
            Children =
            {
                new TextBlock { Text = Localization.Text("Official servers"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = Look.Brush(Look.Text) },
                new TextBlock
                {
                    Text = Localization.Text("This is a modification of the original Brawlhalla client. This is against Ubisoft Terms of Service, use at ")
                           + Localization.Text("your own risk. I am not responsible for your account getting banned. I do not know the chances of you ")
                           + Localization.Text("getting banned, as this is a fresh release."),
                    TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = Look.Brush(Look.Text),
                },
                Row(ok, cancelButton),
            },
        };
        await dialog.ShowDialog(this);
        return accepted;
    }

    async Task ShowNotes(Product product)
    {
        var what = product switch { Product.App => Localization.Text("Excalibur app"), Product.Official => Localization.Text("Official servers"), _ => "Excalibur" };
        var notes = Releases.Notes(product);
        var text = notes == null
            ? Releases.Reached(product) ? Localization.Format($"There is no {what} release yet.") : Localization.Text("The latest release couldn't be checked. Try again when you're online.")
            : notes.Body.Length > 0 ? Plain(notes.Body) : Localization.Text("This release has no description.");
        var dialog = new Window
        {
            Title = Localization.Format($"What's new: {what}"), Width = 640, Height = 520, MinWidth = 420, MinHeight = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Look.Brush(Look.Panel),
        };
        var buttons = Row(Look.Secondary(Localization.Text("Close"), Look.Stop, () => dialog.Close()));
        if (notes?.Url is { } url) buttons.Children.Insert(0, Look.Secondary(Localization.Text("Open on GitHub"), Look.Tag, () => Ui.Browse(url)));
        var head = new StackPanel
        {
            Spacing = 4, Margin = new Thickness(0, 0, 0, 14),
            Children =
            {
                new TextBlock { Text = notes?.Title ?? what, FontSize = 22, FontWeight = FontWeight.Bold, Foreground = Look.Brush(Look.Text), TextWrapping = TextWrapping.Wrap },
                new TextBlock
                {
                    Text = notes?.Published is { } at ? at.ToLocalTime().ToString("d MMMM yyyy, HH:mm") : "", FontSize = 13,
                    Foreground = Look.Brush(Look.Dim), IsVisible = notes?.Published != null,
                },
            },
        };
        var body = new ScrollViewer
        {
            Content = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 21, Foreground = Look.Brush(Look.Text) },
        };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        buttons.Margin = new Thickness(0, 14, 0, 0);
        dialog.Content = new DockPanel { Margin = new Thickness(26), Children = { head, buttons, body } };
        await dialog.ShowDialog(this);
    }

    static string Plain(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            var t = line.TrimEnd();
            var trimmed = t.TrimStart();
            if (trimmed.StartsWith('#')) t = trimmed.TrimStart('#').Trim();
            else if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ")) t = t[..(t.Length - trimmed.Length)] + "•  " + trimmed[2..];
            return t.Replace("**", "").Replace("__", "").Replace("`", "");
        });
        return string.Join("\n", lines).Trim();
    }

    Control Idle()
    {
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 6), Children = { modeOfficial, modeExcalibur } };
        var words = new StackPanel
        {
            Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left,
            Children = { modes, tagPill, title, detail },
        };
        title.Effect = new DropShadowEffect { BlurRadius = 18, Opacity = 0.55, OffsetX = 0, OffsetY = 2 };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { main, gear },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetColumn(actions, 1);
        grid.Children.Add(words);
        grid.Children.Add(actions);
        return grid;
    }

    ServerEntry? SelectedRegion(GameSettings settings) =>
        settings.ManagedRegions().FirstOrDefault(r => r.Address == access.RegionAddress);

    string? SelectManagedRegion(ServerEntry region)
    {
        try
        {
            var settings = new GameSettings(state);
            if (!settings.State.GameRunning) settings.ClearNextManagedRegion();
            access.SelectRegion(region);
            Refresh();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(Localization.Text("Server region"), Localization.Text("Couldn't save your choice. Try again."), NotificationType.Warning);
            return e.Message;
        }
    }

    SettingsView SettingsModel() => new(
        game, game == null ? null : EngineKit.Installed(game), Have, game == null ? null : EngineKit.OfficialInstalled(game),
        latestOfficial?.Name, latestApp?.Name, appUpdate.IsVisible, everythingArmed,
        () => _ = Locate(), () => _ = SwapLauncher(original: true), () => _ = CopyFromSteam(), () => _ = Remove(),
        () => _ = RemoveOfficial(), () => _ = ShowNotes(Product.App), () => _ = RemoveEverything(),
        GameCopy.IsCopy(game), separateArmed, () => _ = DeleteSeparate());

    internal static StackPanel Row(params Control[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var i in items) row.Children.Add(i);
        return row;
    }

    OnlinePage MakeOnline()
    {
        var settings = new GameSettings(state);
        online ??= new OnlineService(new Net.ServerAccounts(Net.ServerAccounts.DefaultFile, () => settings.ServerFile), access);
        return new OnlinePage(online, new OnlineHooks(
            () => access.Owner ? OnlineService.KnownServers(settings) : settings.ManagedRegions(),
            online.UseAsync,
            s => settings.ManagedRegions().Any(r => r.Same(s.Host, s.Port))
                ? SelectManagedRegion(s) : Localization.Text("This region isn't managed by Excalibur."),
            () => state.Paths?.GameReplays ?? state.Paths?.Replays,
            Ui.Browse,
            s => ServerStatus.FetchAsync(s.Host, s.Port),
            () => DateTime.Now,
            () => new ModLibrary(state).Load(),
            (entry, package, uploader) => new ModLibrary(state).InstallDownload(entry, package, uploader),
            () => state.Game,
            () => access.Owner));
    }

    void Show(string name)
    {
        if (!CanShow(name)) return;
        var info = pages.Find(name);
        current = info.Key;
        if (info.Key != "home") gameSettings.IsVisible = false;
        foreach (var (key, button) in nav) button.Classes.Set("selected", key == info.Key);
        page.Content = info.Make();
    }


    void LoadArt()
    {
        home.LoadArt(game);
    }


    async Task ProbeLauncher()
    {
        if (closed || probingApp || working || !appUpdate.IsEnabled) return;
        probingApp = true;
        try
        {
            var known = latestApp?.Name ?? Releases.AppVersion;
            // Alternate independent redirects. Keep the API fallback well below
            // the unauthenticated rate limit, even with frequent window activation.
            var tag = probeTag;
            probeTag = !probeTag;
            var release = tag ? await Releases.ProbeAppTagAsync(known)
                : await Releases.LatestAppAsync(probe: true, known: known);
            if (release == null && !closed && Environment.TickCount64 - lastAppList >= 120000)
            {
                lastAppList = Environment.TickCount64;
                release = await Releases.LatestAppAsync();
            }
            if (closed || working || !appUpdate.IsEnabled || release == null ||
                string.CompareOrdinal(release.Name, latestApp?.Name) <= 0) return;
            latestApp = release;
            await CheckApp();
            Refresh();
        }
        finally { probingApp = false; }
    }

    async Task ProbeUpdates()
    {
        if (closed || !checkedOnline || checkingReleases || working || startingGame || !appUpdate.IsEnabled ||
            Environment.TickCount64 - lastProbe < 3000) return;
        lastProbe = Environment.TickCount64;
        checkingReleases = true;
        try
        {
            var gameRelease = await Releases.LatestAsync(probe: true, known: latest?.Name);
            if (closed || working || startingGame || !appUpdate.IsEnabled) return;
            if (gameRelease == null || string.CompareOrdinal(gameRelease.Name, latest?.Name) <= 0) return;
            latest = gameRelease;
            Refresh();
            if (!state.GameRunning) await UpdateServer();
        }
        finally { checkingReleases = false; }
    }

    async Task CheckOnline()
    {
        if (closed || checkingReleases) return;
        checkingReleases = true;
        try { await CheckAllReleases(); }
        finally { checkingReleases = false; if (!closed && latestApp == null) Refresh(); }
    }

    async Task CheckAllReleases()
    {
        var excaliburTask = Releases.LatestAsync();
        var officialTask = EngineKit.OfficialPaused ? Task.FromResult<OfficialRelease?>(null) : Releases.LatestOfficialAsync();
        var appTask = Releases.LatestAppAsync();
        if (await excaliburTask is { } found && string.CompareOrdinal(found.Name, latest?.Name) >= 0)
            latest = found;
        latestOfficial = await officialTask ?? latestOfficial;
        if (await appTask is { } app && string.CompareOrdinal(app.Name, latestApp?.Name) >= 0)
            latestApp = app;
        checkedOnline = true;
        foreach (var product in Enum.GetValues<Product>())
        {
            var problem = Releases.Problem(product);
            if (problem != null && problem != loggedProblems.GetValueOrDefault(product)) log.Append(Localization.Format($"Update check ({product}): {problem}"));
            loggedProblems[product] = problem;
        }
        await CheckApp();
        Refresh();
        await UpdateServer();
    }

    async Task UpdateServer()
    {
        if (!access.Owner || working || latest?.ServerPackage is not { } package || !HostedServer.UpdateAvailable(package)) return;
        if (engine.Python is not { } python) return;
        if (HostedServer.Running && (await ServerStatus.FetchAsync(HostedServer.Address))?.Players is not 0) return;
        try
        {
            await HostedServer.UpdateAsync(package, python, new Progress<double>());
            if (game is { } g) EngineKit.AddOwnServer(g);
            Notify(Localization.Text("Server updated"), Localization.Format($"Your server now runs Excalibur {latest.Name}'s version."), NotificationType.Information);
        }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException)
        {
            log.Append(Localization.Format($"Server update: {e.Message}"));
        }
    }

    async Task CheckApp()
    {
        var candidate = latestApp;
        var available = await AppUpdate.AvailableAsync(candidate);
        if (candidate != latestApp || closed) return;
        appUpdate.IsVisible = available;
        if (appUpdate.IsVisible && latestApp != null && notifiedApp != latestApp.Name)
        {
            notifiedApp = latestApp.Name;
            Notify(Localization.Text("App update"), Localization.Format($"Excalibur app {latestApp.Name} is ready. Press App update to get it."), NotificationType.Information);
        }
    }

    void Refresh()
    {
        if (working) return;
        var before = game;
        state.Poll();
        if (game != before) LoadArt();
        var running = state.GameRunning;
        if (game != null && official)
        {
            RefreshOfficial(running);
            return;
        }
        var installed = game == null ? null : EngineKit.Installed(game);
        var have = Have;
        var supported = game != null && EngineKit.GameMatches(game, latest);
        var copy = GameCopy.IsCopy(game);
        var steam = copy ? SteamSide(false) : default;
        var filesNote = CheckFiles(latest?.GameFileList);
        main.IsEnabled = !running && !startingGame;
        if (game == null)
        {
            Status(Localization.Text("Brawlhalla not found"), Localization.Text("Install it from Steam, or show where it is."), Localization.Text("Locate"), Look.Folder, () => _ = Locate());
            main.IsEnabled = true;
        }
        else if (latestApp == null)
        {
            Status(Localization.Text("Checking for the latest version..."),
                checkedOnline ? Localization.Text("Can't reach the update server right now.") : "",
                Localization.Text("Retry check"), Look.Refresh, () => _ = CheckOnline());
            main.IsEnabled = checkedOnline && !checkingReleases && !running;
        }
        else if (!LauncherCurrent())
        {
            Status(Localization.Text("Launcher update required"),
                Localization.Text("Update the launcher to start the game."),
                appUpdate.IsVisible ? Localization.Text("Update launcher") : Localization.Text("Retry check"),
                appUpdate.IsVisible ? Look.Download : Look.Refresh,
                () => _ = appUpdate.IsVisible ? UpdateApp() : CheckOnline());
            main.IsEnabled = !running && !working && !startingGame && appUpdate.IsEnabled;
        }
        else if (!copy)
        {
            Status(Localization.Text("Separate install"), Localization.Text("Excalibur runs from its own copy of the game, started from this app. Steam's folder isn't touched."),
                installed == null ? Localization.Text("Install") : Localization.Text("Update"), Look.Download, () => _ = Install());
            main.IsEnabled = have != null && supported && !running;
        }
        else if (copy && !steam.Checked)
        {
            Status(Localization.Text("Checking Brawlhalla version"), Localization.Text("Checking this copy against Steam. Keep Brawlhalla installed in Steam so its version can be verified."),
                Localization.Text("Play"), Look.Play, () => { });
            main.IsEnabled = false;
        }
        else if (copy && steam.Changed)
        {
            if (steam.Matches && latest != null)
            {
                Status(Localization.Text("Update available"), Localization.Format($"Excalibur {latest.Name} supports Steam's Brawlhalla. Update copies the new files and rebuilds Excalibur."),
                    Localization.Text("Update"), Look.Refresh, () => _ = UpdateCopy());
                main.IsEnabled = !running;
            }
            else
            {
                Status(Localization.Text("Brawlhalla version doesn't match"), Localization.Format($"Steam updated Brawlhalla. This copy uses {EngineKit.InstalledVersion(game) ?? "an older version"}. Waiting for a compatible Excalibur release."),
                    Localization.Text("Play"), Look.Play, () => { });
                main.IsEnabled = false;
            }
        }
        else if (installed != null && EngineKit.Original(game))
        {
            Status(Localization.Text("Original game"), "Brawlhalla.exe is Steam's own right now. Use Excalibur switches back in seconds.",
                Localization.Text("Use Excalibur"), Look.Play, () => _ = SwapLauncher(original: false));
            main.IsEnabled = !running;
        }
        else if (installed == null || !EngineKit.LauncherOk(game))
        {
            Status(Localization.Text("Ready to install"), installed != null ? Localization.Text("Steam put Brawlhalla's own launcher back. Install Excalibur again.")
                : !supported ? filesNote ?? Localization.Text("This Brawlhalla version isn't supported yet. Waiting for a compatible Excalibur release.")
                : have == null ? Releases.LatestUrl == null ? Localization.Text("This copy of the app has no release address.")
                    : !checkedOnline ? Localization.Text("Checking for the latest version...")
                    : Releases.Reached(Product.Excalibur) ? Localization.Text("No Excalibur release yet.") : Localization.Text("Can't reach the update server right now.")
                : "", Localization.Text("Install"), Look.Download, () => _ = Install());
            main.IsEnabled = have != null && supported && !running;
            if (installed == null && have != null && GameCopy.NeedsSteamFiles(copy, supported, SteamSide(false).Matches))
            {
                Status(Localization.Text("Ready to install"), Localization.Format($"Excalibur {have} is out for Steam's new Brawlhalla. Install brings in its new game files from Steam first."),
                    Localization.Text("Install"), Look.Download, () => _ = UpdateCopy());
                main.IsEnabled = !running;
            }
        }
        else if (have != null && installed != have && GameCopy.ForcesUpdate(copy, supported, SteamSide(false).Matches))
        {
            var fromSteam = GameCopy.NeedsSteamFiles(copy, supported, true);
            Status(Localization.Text("Update available"), supported ? Localization.Format($"Excalibur {have} is ready.")
                : fromSteam ? Localization.Format($"Excalibur {have} is out for Steam's new Brawlhalla. The update brings in its new game files from Steam first.")
                : filesNote ?? Localization.Text("Brawlhalla was updated. Excalibur will update for it soon."), fromSteam ? Localization.Text("Update separate install") : Localization.Text("Update"), Look.Refresh,
                () => _ = fromSteam ? UpdateCopy() : Install());
            main.IsEnabled = (supported || fromSteam) && !running;
        }
        else if (!EngineKit.InstalledGameMatches(game, false))
        {
            Status(Localization.Text("Waiting for an update"), copy
                    ? Localization.Text("This copy's game files changed. Excalibur can be played again once it updates for them.")
                    : Localization.Text("Steam updated Brawlhalla. Excalibur can be played again once it updates for this version."),
                Localization.Text("Play"), Look.Play, () => { });
            main.IsEnabled = false;
        }
        else
        {
            Status(running ? Localization.Text("Playing") : Localization.Text("Ready to play"),
                running ? "" : GameCopy.Behind(copy, installed, have, SteamSide(false).Changed, "Excalibur") ?? Localization.Text("Everything is up to date."),
                Localization.Text("Play"), Look.Play, () => _ = PlayExcalibur());
        }
        if (running && (title.Text == Localization.Text("Ready to install") || title.Text == Localization.Text("Update available")))
            detail.Text = Localization.Text("Close Brawlhalla first.");
        tag.Text = installed is { Length: > 0 } ? installed : have ?? "Excalibur";
        Cards(installed, have, supported);
    }

    string? lastFilesNote;

    string? CheckFiles(IReadOnlyDictionary<string, string>? list)
    {
        var note = EngineKit.FilesNote(game, list);
        if (note != null && note != lastFilesNote) log.Append(note);
        lastFilesNote = note;
        return note;
    }

    void RefreshOfficial(bool running)
    {
        var installed = EngineKit.OfficialInstalled(game!);
        var have = latestOfficial?.Name;
        var supported = EngineKit.OfficialMatches(game!, latestOfficial);
        var waitingFor = (supported ? null : CheckFiles(latestOfficial?.GameFileList))
                         ?? Localization.Text("Brawlhalla was updated. Official will update for it soon.");
        if (supported) CheckFiles(latestOfficial?.GameFileList);
        var oldKit = installed != null && EngineKit.OfficialOnOldKit(game!);
        var copy = GameCopy.IsCopy(game);
        main.IsEnabled = !running;
        if (installed != null && EngineKit.Original(game!))
        {
            Status(Localization.Text("Original game"), "Brawlhalla.exe is Steam's own right now. Use Official switches back in seconds.",
                Localization.Text("Use Official"), Look.Play, () => _ = SwapLauncher(original: false));
            main.IsEnabled = !running;
        }
        else if (installed == null || !EngineKit.LauncherOk(game!))
        {
            Status(Localization.Text("Official servers"), latestOfficial == null
                    ? Releases.Repo(Product.Official) == null ? Localization.Text("This copy of the app has no Official release address.")
                    : !checkedOnline ? Localization.Text("Checking for the latest version...")
                    : Releases.Reached(Product.Official) ? Localization.Text("No Official release yet.") : Localization.Text("Can't reach the update server right now.")
                : !supported ? waitingFor
                : "", Localization.Text("Install"), Look.Download, () => _ = Install());
            main.IsEnabled = latestOfficial != null && supported && !running;
        }
        else if (have != null && installed != have && supported && !running && autoOfficial != have
                 && !EngineKit.InstalledGameMatches(game!, true))
        {
            autoOfficial = have;
            Status(Localization.Text("Updating"), Localization.Format($"Official {have} is ready for this Brawlhalla version."), Localization.Text("Update"), Look.Refresh, () => _ = Install());
            Dispatcher.UIThread.Post(() => _ = Install());
        }
        else if (have != null && (installed != have || oldKit) && GameCopy.ForcesUpdate(copy, supported, SteamSide(true).Matches))
        {
            var fromSteam = GameCopy.NeedsSteamFiles(copy, supported, true);
            Status(Localization.Text("Update available"), fromSteam ? Localization.Format($"Official {have} is out for Steam's new Brawlhalla. The update brings in its new game files from Steam first.")
                : !supported ? waitingFor : installed != have ? Localization.Format($"Official {have} is ready.")
                : Localization.Text("Excalibur was updated. Press Update to rebuild Official on the new engine."), fromSteam ? Localization.Text("Update separate install") : Localization.Text("Update"), Look.Refresh,
                () => _ = fromSteam ? UpdateCopy() : Install());
            main.IsEnabled = (supported || fromSteam) && !running;
        }
        else if (!EngineKit.InstalledGameMatches(game!, true))
        {
            Status(Localization.Text("Waiting for an update"), Localization.Text("Steam updated Brawlhalla. Until Official updates for it, Play starts Brawlhalla's own game."),
                Localization.Text("Play"), Look.Play, () => GameFinder.Play(game));
        }
        else
        {
            Status(running ? Localization.Text("Playing") : Localization.Text("Ready to play"), running ? "" : GameCopy.Behind(copy, installed, have, SteamSide(true).Changed, "Official") ?? Localization.Text("Everything is up to date."),
                Localization.Text("Play"), Look.Play, () => GameFinder.Play(game));
        }
        if (running && (title.Text == Localization.Text("Official servers") || title.Text == Localization.Text("Update available")))
            detail.Text = Localization.Text("Close Brawlhalla first.");
        tag.Text = installed is { Length: > 0 } ? Localization.Format($"Official {installed}") : have != null ? Localization.Format($"Official {have}") : Localization.Text("Official");
        Cards(installed, have, supported);
    }

    void Cards(string? installed, string? have, bool supported)
    {
        versionValue.Text = InstalledText(installed);
        versionSub.Text = (installed == null ? (have != null ? Localization.Format($"Latest {have}") : "") : have == null ? "" : installed == have ? Localization.Text("Up to date") : Localization.Format($"Update to {have}"))
                          + Localization.Format($"{(installed == null && have == null ? "" : " · ")}App {Releases.AppVersion ?? "dev"}");
        gameValue.Text = game == null ? Localization.Text("Not found") : supported ? Localization.Text("Found") : Localization.Text("Not supported yet");
        gameSub.Text = game ?? "";
        var (runs, errors) = RecentRuns();
        runsValue.Text = runs == 0 ? Localization.Text("No runs yet") : Localization.Format($"{runs} run{(runs == 1 ? "" : "s")}");
        runsSub.Text = runs == 0 ? "" : errors == 0 ? Localization.Text("No errors") : Localization.Format($"{errors} with errors");
    }

    string? Have => latest?.Name;

    internal static string InstalledText(string? installed) =>
        installed is { Length: > 0 } ? installed : installed != null ? Localization.Text("Installed") : Localization.Text("Not installed");

    (int Runs, int Errors) RecentRuns()
    {
        if (LogsPage.Docs(game) is not { } docs) return (0, 0);
        var runs = LogsPage.Sessions(docs);
        return (runs.Count, runs.Count(r => r.Name.EndsWith("(errors)", StringComparison.Ordinal)));
    }

    public static Border Toast()
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Foreground = Look.Brush(Look.Text), MaxWidth = 640 };
        var toast = new Border
        {
            Child = text, Background = Look.Brush(Look.Panel), BorderBrush = Look.Brush(Look.Accent), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 10), Margin = new Thickness(0, 0, 0, 24),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false,
        };
        Grid.SetColumnSpan(toast, 2);
        var hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        hide.Tick += (_, _) => { hide.Stop(); toast.IsVisible = false; };
        toast.PointerPressed += (_, _) => { hide.Stop(); toast.IsVisible = false; };
        Ui.Said += said => Ui.OnUi(() =>
        {
            text.Text = said;
            toast.IsVisible = true;
            hide.Stop();
            hide.Start();
        });
        return toast;
    }

    void Status(string head, string sub, string button, string icon, Action action)
    {
        title.Text = head;
        detail.Text = sub;
        Look.SetContent(main, button, icon);
        mainAction = action;
    }


    async Task CleanRebuild()
    {
        if (game == null || working) return;
        if (!await CheckInstallVersion()) return;
        if (GameFinder.GameRunning()) { detail.Text = Localization.Text("Close Brawlhalla first."); return; }
        var serverWasRunning = HostedServer.Running;
        try
        {
            if (serverWasRunning) await HostedServer.StopAsync();
            await Task.Run(() => EngineKit.Clean(kit: latest != null, officialLayer: official && latestOfficial != null));
            log.Append(Localization.Text("Clean rebuild: removed the build folder and the downloads. Downloading and building again."));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            detail.Text = Localization.Format($"Couldn't clear Excalibur's files. Close anything started from the app and try again. {e.Message}");
            return;
        }
        await Install(fresh: true, versionChecked: true);
        if (serverWasRunning && engine.Python is { } python && !HostedServer.Running) HostedServer.Start(python);
    }

    bool LauncherCurrent() => !upgradeRequired && Releases.CanInstall(Releases.AppVersion, latestApp?.Name, latest?.MinimumApp);

    async Task<bool> CheckInstallVersion()
    {
        if (working) return false;
        working = true;
        try
        {
            var newest = await Releases.LatestAppAsync();
            if (newest == null || latest == null)
            {
                detail.Text = Localization.Text("Can't reach the update server right now.");
                return false;
            }
            if (string.CompareOrdinal(newest.Name, latestApp?.Name) >= 0) latestApp = newest;
            if (LauncherCurrent()) return true;
            await CheckApp();
            Notify(Localization.Text("Launcher update required"),
                Localization.Text("Update the Excalibur launcher before installing or updating the game."), NotificationType.Warning);
            return false;
        }
        finally { working = false; }
    }

    async Task Install(bool fresh = false, bool versionChecked = false)
    {
        if (game == null || working) return;
        if (!versionChecked && !await CheckInstallVersion()) return;
        if (game == null || working) return;
        if (GameFinder.GameRunning()) { detail.Text = Localization.Text("Close Brawlhalla first."); return; }
        var isOfficial = official;
        if (isOfficial && latestOfficial == null) return;
        if (isOfficial && !project.Settings.OfficialAccepted)
        {
            if (!await ConfirmOfficial()) return;
            project.Settings.OfficialAccepted = true;
            project.Settings.Mode = "official";
            project.Settings.Save();
        }
        var updating = isOfficial ? EngineKit.OfficialInstalled(game) != null : EngineKit.Installed(game) != null;
        if (!GameCopy.IsCopy(game))
        {
            var steam = game;
            if (EngineKit.EngineInstalled(steam) && !EngineKit.Original(steam))
            {
                working = true;
                try { await engine.SwapLauncherAsync(steam, true, log.Append); }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    Notify(Localization.Text("Couldn't restore Steam's launcher"), e.Message, NotificationType.Error);
                    return;
                }
                finally { working = false; Refresh(); }
            }
            if (!await CopyGame(steam, ExcaliburFolders.Game, steam)) return;
            if (game == null || !GameCopy.IsCopy(game)) return;
        }
        project.Settings.InstallPlace = InstallPlace.Own;
        project.Settings.Save();
        working = true;
        cancel = new CancellationTokenSource();
        log.Clear();
        idle.IsVisible = false;
        appUpdate.IsVisible = false;
        progress.IsVisible = true;
        progress.Begin(isOfficial ? EngineKit.OfficialDownloadSize(latestOfficial, latest) : EngineKit.DownloadSize(latest));
        bool ok = false;
        string? failure = null;
        try
        {
            Action<double, double, long> download = (p, speed, size) => Ui.OnUi(() => progress.Download(p, speed, size));
            Action unpacking = () => Ui.OnUi(progress.Unpacking);
            Action<int> step = n => Ui.OnUi(() => progress.DriverStep(n));
            Action<string> line = text =>
            {
                log.Append(text);
                Ui.OnUi(() => progress.Line(text));
            };
            if (isOfficial) await engine.InstallOfficialAsync(game, latestOfficial!, latest, download, unpacking, step, line, cancel.Token, fresh);
            else await engine.InstallAsync(game, latest, download, unpacking, step, line, cancel.Token, fresh);
            EngineKit.WriteMode(game, official);
            ok = true;
        }
        catch (OperationCanceledException) { failure = "Stopped."; }
        catch (Exception e) when (e is InvalidOperationException or IOException or HttpRequestException
                                      or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            failure = e.Message;
        }
        progress.Finish(ok);
        working = false;
        progress.IsVisible = false;
        idle.IsVisible = true;
        cancel.Dispose();
        cancel = null;
        Refresh();
        await CheckApp();
        if (ok)
        {
            var what = isOfficial ? "Official" : "Excalibur";
            var version = isOfficial ? EngineKit.OfficialInstalled(game) : EngineKit.Installed(game);
            Notify(updating ? Localization.Format($"{what} updated") : Localization.Format($"{what} installed"),
                Localization.Format($"{version} is ready in {InstallProgress.Clock(progress.Elapsed)}. Press Play, or start Brawlhalla from Steam."), NotificationType.Success);
        }
        else if (failure != null)
        {
            title.Text = failure == "Stopped." ? Localization.Text("Stopped") : Localization.Text("Didn't finish");
            detail.Text = Localization.Text(failure);
            if (failure != "Stopped.") Notify(isOfficial ? Localization.Text("Official didn't install") : Localization.Text("Excalibur didn't install"), Localization.Text(failure), NotificationType.Error);
        }
    }

    void Notify(string head, string text, NotificationType type)
    {
        notes?.Show(new Notification(head, text, type, TimeSpan.FromSeconds(12)));
        if (!IsActive && OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } hwnd)
        {
            var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = hwnd, Flags = 3 | 12, Count = 0 };
            FlashWindowEx(ref info);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    static extern bool FlashWindowEx(ref FlashInfo info);

    async Task UpdateApp()
    {
        if (latestApp == null || working || !appUpdate.IsEnabled || startingGame) return;
        appUpdate.IsEnabled = false;
        main.IsEnabled = false;
        try
        {
            await AppUpdate.ApplyAsync(latestApp, new Progress<double>(p => SetButtonText(appUpdate, Localization.Format($"Updating the app {p:P0}"))));
            Close();
        }
        catch (Exception e) when (e is IOException or HttpRequestException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetButtonText(appUpdate, Localization.Text("App update failed. Try again"));
            appUpdate.IsEnabled = true;
            Refresh();
        }
    }

    static void SetButtonText(Button b, string text)
    {
        if (b.Content is StackPanel { Children: [_, TextBlock t] }) t.Text = text;
    }

    async Task Remove()
    {
        if (game == null || working || GameFinder.GameRunning() || GameCopy.IsCopy(game)) return;
        working = true;
        try { await engine.RemoveAsync(game, log.Append); }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { log.Append(e.Message); }
        finally
        {
            working = false;
            Refresh();
            Show("home");
            Notify(Localization.Text("Excalibur removed"), Localization.Text("Brawlhalla is back to Steam's own game. Your saves are kept."), NotificationType.Information);
        }
    }

    async Task SwapLauncher(bool original)
    {
        if (game == null || working || EngineKit.Installed(game) == null) return;
        if (original && GameCopy.IsCopy(game)) return;
        if (GameFinder.GameRunning()) { detail.Text = Localization.Text("Close Brawlhalla first."); return; }
        working = true;
        try
        {
            await engine.SwapLauncherAsync(game, original, log.Append);
            Notify(original ? Localization.Text("Original game") : official ? Localization.Text("Official") : "Excalibur",
                original ? "Brawlhalla.exe is Steam's own again. Excalibur and Official stay built for when you switch back."
                    : "Brawlhalla.exe starts " + (official ? Localization.Text("Official") : "Excalibur") + Localization.Text(" again."), NotificationType.Information);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            log.Append(e.Message);
            detail.Text = e.Message;
        }
        finally
        {
            working = false;
            Refresh();
            Show("home");
        }
    }

    async Task RemoveOfficial()
    {
        if (game == null || working || GameFinder.GameRunning() || (GameCopy.IsCopy(game) && EngineKit.Installed(game) == null)) return;
        working = true;
        try { await engine.RemoveOfficialAsync(game, log.Append); }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { log.Append(e.Message); }
        finally
        {
            working = false;
            Refresh();
            Show("settings");
            Notify(Localization.Text("Official removed"), Localization.Text("You're back on Excalibur. Official's saves are kept."), NotificationType.Information);
        }
    }

    async Task RemoveEverything()
    {
        if (working) return;
        if (!everythingArmed)
        {
            everythingArmed = true;
            DispatcherTimer.RunOnce(() => { everythingArmed = false; if (current == "settings") Show("settings"); }, TimeSpan.FromSeconds(4));
            Show("settings");
            return;
        }
        everythingArmed = false;
        if (GameFinder.GameRunning()) return;
        working = true;
        var copy = GameCopy.IsCopy(game) ? game : null;
        try
        {
            if (HostedServer.Running) await HostedServer.StopAsync();
            await engine.RemoveEverythingAsync(game, log.Append);
            if (copy != null)
            {
                await GameCopy.DeleteAsync(copy);
                ForgetGame();
            }
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { log.Append(e.Message); }
        finally
        {
            working = false;
            Refresh();
            Show("home");
            Notify(Localization.Text("Everything removed"), Localization.Text("Excalibur, its saves and its files are gone. You can delete this app now."), NotificationType.Information);
        }
    }

    async Task DeleteSeparate()
    {
        if (game == null || working || !GameCopy.IsCopy(game)) return;
        if (GameFinder.GameRunning())
        {
            Notify(Localization.Text("Close Brawlhalla first"), Localization.Text("The separate install can't be deleted while the game runs."), NotificationType.Warning);
            return;
        }
        if (!separateArmed)
        {
            separateArmed = true;
            DispatcherTimer.RunOnce(() => { separateArmed = false; if (current == "settings") Show("settings"); }, TimeSpan.FromSeconds(4));
            Show("settings");
            return;
        }
        separateArmed = false;
        await DeleteSeparateNow();
        Show("settings");
    }

    async Task<string?> DeleteSeparateNow()
    {
        if (game == null || working || !GameCopy.IsCopy(game)) return Localization.Text("There's no separate install to delete.");
        if (GameFinder.GameRunning()) return Localization.Text("Close Brawlhalla first.");
        working = true;
        var copy = game;
        string? why = null;
        try
        {
            await GameCopy.DeleteInstallAsync(copy);
            ForgetGame();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            why = e.Message;
            log.Append(e.Message);
        }
        finally
        {
            working = false;
            Refresh();
        }
        Notify(why == null ? Localization.Text("Separate install deleted") : Localization.Text("Not deleted"),
            why ?? Localization.Text("Excalibur's copy of the game is gone. Saves, settings, replays and mods are kept."),
            why == null ? NotificationType.Information : NotificationType.Warning);
        return why;
    }

    void ForgetGame()
    {
        project.Settings.InstallPlace = null;
        project.Settings.GameFolder = null;
        project.Settings.Save();
        game = GameFinder.Find(project.Settings);
        LoadArt();
        Refresh();
    }

    async Task Locate()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Localization.Text("Brawlhalla's folder") });
        var path = picked.FirstOrDefault()?.TryGetLocalPath();
        if (path == null) return;
        if (!GameFinder.IsGame(path))
        {
            Notify(Localization.Text("Not Brawlhalla's folder"), Localization.Format($"{path} has no BrawlhallaAir.swf. Pick the folder that holds the game's files."), NotificationType.Warning);
            return;
        }
        UseFolder(path);
    }

    void UseFolder(string path)
    {
        project.Settings.GameFolder = path;
        project.Settings.Save();
        game = path;
        LoadArt();
        Refresh();
    }

    async Task CopyFromSteam()
    {
        if (working || GameFinder.SteamInstall() is not { } steam) return;
        if (GameFinder.GameRunning()) { detail.Text = Localization.Text("Close Brawlhalla first."); return; }
        if (!GameFinder.IsSteamInstall(game)) return;
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Localization.Text("Folder for the separate copy") });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
        var target = !Directory.EnumerateFileSystemEntries(folder).Any() || GameFinder.IsGame(folder) ? folder : Path.Combine(folder, "Brawlhalla");
        if (GameFinder.IsSteamInstall(target))
        {
            Notify(Localization.Text("Pick another folder"), Localization.Text("That is Steam's own copy of the game."), NotificationType.Warning);
            return;
        }
        if (GameCopy.IsCopy(target) && EngineKit.Installed(target) != null && !EngineKit.GameMatches(steam, latest))
        {
            Notify(Localization.Text("Not updated yet"), Localization.Text("Waiting for a compatible Excalibur release for Steam's new Brawlhalla."), NotificationType.Warning);
            return;
        }
        if (!await CopyGame(steam, target, steam)) return;
        Notify(Localization.Text("Separate copy ready"), Localization.Text("Steam's updates won't change this copy. When Excalibur is out for a new Brawlhalla, Update separate install on the main page brings it up to date."),
            NotificationType.Information);
    }

    async Task PlayExcalibur()
    {
        if (startingGame || working || game is not { } target || GameFinder.GameRunning()) return;
        if (GameFinder.IsSteamInstall(target)) { await Install(); return; }
        startingGame = true;
        main.IsEnabled = false;
        try { await LaunchExcalibur(target); }
        finally
        {
            startingGame = false;
            Refresh();
        }
    }

    Task LaunchPreview(string target)
    {
        if (!access.Owner || GameFinder.GameRunning() || !EngineKit.InstalledGameMatches(target, false))
            throw new InvalidOperationException(Localization.Text("Close the game and verify the prepared client before testing online."));
        var preview = new AppState(project) { Game = target };
        return LaunchExcalibur(target, preview);
    }

    async Task LaunchExcalibur(string target, AppState? preview = null)
    {
        if (!LauncherCurrent() || !appUpdate.IsEnabled) { Refresh(); return; }
        if (GameCopy.IsCopy(target))
        {
            var steam = await Task.Run(() => GameCopy.SteamState(target, GameFinder.SteamInstall(), _ => false));
            if ((preview ?? state).Game != target || !steam.Checked || steam.Changed)
            {
                steamCheck = default;
                Refresh();
                return;
            }
        }
        if (!EngineKit.InstalledGameMatches(target, false)) { Refresh(); return; }
        var settings = new GameSettings(preview ?? state);
        try
        {
            var requested = settings.NextManagedRegion();
            var region = requested ?? SelectedRegion(settings) ?? await ServerStatus.SelectRegionAsync(settings.ManagedRegions());
            if (!LauncherCurrent() || !appUpdate.IsEnabled) return;
            settings.SetGameTicket(region, await access.GameTicket());
            if (requested != null) access.SelectRegion(region);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            HandleLaunchError(e);
            return;
        }
        var engineOptions = settings.Engine();
        if (engineOptions.SpecialK && engineOptions.SpecialKWorks && SpecialKTool.Installed)
        {
            try { SpecialKTool.ApplyFrameRate(target, settings.FrameRate()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                log.Append(Localization.Text("Special K FPS setting: ") + e.Message);
                Notify("Special K", Localization.Text("Couldn't apply the launcher FPS limit. See Logs."), NotificationType.Warning);
            }
        }
        GameFinder.Play(target);
        Refresh();
    }

    void HandleLaunchError(Exception error)
    {
        if (error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.UpgradeRequired })
            upgradeRequired = true;
        if (upgradeRequired || (latestApp != null && !LauncherCurrent()))
        {
            Notify(Localization.Text("Launcher update required"),
                Localization.Text("Update the launcher to start the game."), NotificationType.Warning);
            _ = ProbeLauncher();
            _ = CheckOnline();
        }
        else if (error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden })
            Notify(Localization.Text("Excalibur access"), Localization.Text("Check your Discord sign-in and account access."), NotificationType.Warning);
        else if (error is OperationCanceledException or HttpRequestException { StatusCode: null or >= System.Net.HttpStatusCode.InternalServerError })
            Notify(Localization.Text("Excalibur access"), Localization.Text("The sign-in server is unavailable. Try again later."), NotificationType.Warning);
        else if (error is IOException or UnauthorizedAccessException)
            Notify(Localization.Text("Excalibur access"), Localization.Text("Check write access to the game settings."), NotificationType.Warning);
        else
        {
            Notify(Localization.Text("Launcher update required"),
                Localization.Text("Update the launcher to start the game."), NotificationType.Warning);
            _ = ProbeLauncher();
        }
        Refresh();
    }

    (string Key, DateTime At, bool Matches, bool Changed, bool Checked) steamCheck;
    bool steamChecking;

    (bool Matches, bool Changed, bool Checked) SteamSide(bool forOfficial)
    {
        var key = $"{game}|{forOfficial}|{latest?.Name}|{latestOfficial?.Name}";
        var known = steamCheck.Key == key;
        if ((!known || DateTime.UtcNow - steamCheck.At > TimeSpan.FromSeconds(20)) && !steamChecking && game is { } copy)
        {
            steamChecking = true;
            var release = latest;
            var officialRelease = latestOfficial;
            Task.Run(() => GameCopy.SteamState(copy, GameFinder.SteamInstall(),
                    steam => forOfficial ? EngineKit.OfficialMatches(steam, officialRelease) : release != null && EngineKit.GameMatches(steam, release)))
                .ContinueWith(done => Dispatcher.UIThread.Post(() =>
                {
                    steamChecking = false;
                    if (!done.IsCompletedSuccessfully) { steamCheck = default; return; }
                    var changed = steamCheck.Key != key || (steamCheck.Matches, steamCheck.Changed, steamCheck.Checked) != done.Result;
                    steamCheck = (key, DateTime.UtcNow, done.Result.Matches, done.Result.Changed, done.Result.Checked);
                    if (changed) Refresh();
                }));
        }
        return known ? (steamCheck.Matches, steamCheck.Changed, steamCheck.Checked) : (false, false, false);
    }

    async Task UpdateCopy()
    {
        if (working || game is not { } copy || GameFinder.SteamInstall() is not { } steam) return;
        if (!await CheckInstallVersion()) return;
        if (GameFinder.GameRunning()) { detail.Text = Localization.Text("Close Brawlhalla first."); return; }
        if (official ? !EngineKit.OfficialMatches(steam, latestOfficial) : latest == null || !EngineKit.GameMatches(steam, latest))
        {
            Notify(Localization.Text("Waiting for an update"), Localization.Text("Steam's Brawlhalla doesn't match the available release yet."), NotificationType.Warning);
            return;
        }
        steamCheck = default;
        if (!await CopyGame(steam, copy, copy)) return;
        steamCheck = default;
        await Install(versionChecked: true);
    }

    async Task<bool> CopyGame(string steam, string target, string from)
    {
        working = true;
        Show("home");
        title.Text = Localization.Text("Copying Brawlhalla");
        main.IsEnabled = false;
        var failed = false;
        try
        {
            await GameCopy.MakeAsync(steam, target, p => Dispatcher.UIThread.Post(() => detail.Text = Localization.Format($"{p:P0} of {steam}")), CancellationToken.None);
            GameCopy.CarrySaves(from, target);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            failed = true;
            log.Append(e.Message);
            Notify(Localization.Text("The copy didn't finish"), e.Message, NotificationType.Error);
        }
        finally
        {
            working = false;
        }
        if (failed)
        {
            Refresh();
            return false;
        }
        UseFolder(target);
        Show("home");
        return true;
    }

}
