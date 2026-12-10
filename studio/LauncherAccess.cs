using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ExcaliburStudio;

public sealed class LauncherAccess(Uri endpoint)
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    static string SessionProfile
    {
        get
        {
#if ACCESS_TEST_PROFILE
            return "-test-member";
#else
            return "";
#endif
        }
    }
    string FileName => Path.Combine(ExcaliburFolders.Studio, "access-session-" +
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri)))[..16] + SessionProfile + ".txt");
    string? token;
    public string? RegionAddress { get; private set; }
    public JsonNode? Account { get; private set; }
    public bool Approved => (string?)Account?["status"] == "approved";
    public bool Admin => Approved && (string?)Account?["role"] is "admin" or "owner";
    public bool Owner => Approved && (string?)Account?["role"] == "owner";

    public string? AvatarKey => Approved ? $"{Account?["discord_id"]}:{Account?["avatar"]}" : null;

    public async Task<Avalonia.Media.Imaging.Bitmap?> LoadAvatarAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "/api/access/avatar"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var reply = await Http.SendAsync(request);
            reply.EnsureSuccessStatusCode();
            using var image = new MemoryStream(await reply.Content.ReadAsByteArrayAsync());
            return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(image, 64);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or ArgumentException)
        {
            return null;
        }
    }

    public static LauncherAccess? Create()
    {
        var url = typeof(LauncherAccess).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "AccessUrl")?.Value;
        if (string.IsNullOrEmpty(url)) url = Environment.GetEnvironmentVariable("EXCALIBUR_ACCESS_URL");
        if (string.IsNullOrEmpty(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)))
            throw new InvalidOperationException("Excalibur access requires HTTPS or a local test server.");
        return new LauncherAccess(uri);
    }

    async Task<JsonNode?> Send(string path, Dictionary<string, string>? form = null, CancellationToken cancel = default)
    {
        using var req = new HttpRequestMessage(form == null ? HttpMethod.Get : HttpMethod.Post, new Uri(endpoint, path));
        if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (form != null) req.Content = new FormUrlEncodedContent(form);
        using var reply = await Http.SendAsync(req, cancel);
        if (reply.StatusCode == System.Net.HttpStatusCode.Unauthorized && path == "/api/access/self")
        {
            token = null;
            File.Delete(FileName);
            File.Delete(FileName + ".region");
            RegionAddress = null;
            return null;
        }
        reply.EnsureSuccessStatusCode();
        return JsonNode.Parse(await reply.Content.ReadAsStringAsync(cancel));
    }

    public async Task Refresh()
    {
        token ??= File.Exists(FileName) ? File.ReadAllText(FileName).Trim() : null;
        Account = token == null ? null : await Send("/api/access/self");
        RegionAddress ??= token != null && File.Exists(FileName + ".region")
            ? File.ReadAllText(FileName + ".region").Trim() : null;
    }

    public void SelectRegion(ServerEntry region)
    {
        if (!Approved) throw new InvalidOperationException("Sign in before selecting a region.");
        File.WriteAllText(FileName + ".region", region.Address);
        RegionAddress = region.Address;
    }

    public async Task<string> GameTicket()
    {
        if (!Approved) throw new InvalidOperationException("Excalibur access is required.");
        var reply = await Send("/api/access/game-ticket", new());
        return (string?)reply?["token"] ?? throw new InvalidOperationException("No game ticket returned.");
    }

    public async Task SignIn()
    {
        var verifier = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var challenge = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var url = new Uri(endpoint, "/api/access/login?challenge=" + challenge).AbsoluteUri;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        while (token == null)
        {
            await Task.Delay(2000, cancel.Token);
            var result = await Send("/api/access/exchange", new() { ["verifier"] = verifier }, cancel.Token);
            token = (string?)result?["token"];
        }
        Directory.CreateDirectory(ExcaliburFolders.Studio);
        File.Delete(FileName + ".region");
        RegionAddress = null;
        File.WriteAllText(FileName, token);
        await Refresh();
    }

    public Control Players()
    {
        if (!Admin) return new TextBlock { Text = "Administrator access required." };
        var rows = new StackPanel { Spacing = 9 };
        var search = new TextBox { PlaceholderText = "Search by name or Discord ID", MinWidth = 240 };
        var status = new TextBlock { Foreground = Look.Brush(Look.Dim) };
        var tabs = new TabControl();
        JsonArray entries = [];
        bool busy = false;
        string[] titles = ["Requests", "Active players", "Blacklist"];
        string[] labels = ["pending", "approved"];
        static string Text(JsonNode? value) => (string?)value ?? "";
        bool InTab(JsonObject item, int tab) => tab == 2
            ? Text(item["status"]) is "banned" or "rejected" : Text(item["status"]) == labels[tab];

        void Render()
        {
            var tab = Math.Clamp(tabs.SelectedIndex, 0, 2);
            var filter = search.Text?.Trim() ?? "";
            rows.Children.Clear();
            var people = entries.OfType<JsonObject>().ToArray();
            for (var i = 0; i < titles.Length; i++)
                ((TabItem)tabs.Items[i]!).Header = $"{titles[i]} ({people.Count(p => InTab(p, i))})";
            foreach (var person in people.Where(p => InTab(p, tab)))
            {
                var game = Text(person["game_name"]);
                var discord = Text(person["discord_name"]);
                var id = Text(person["discord_id"]);
                if (!new[] { game, discord, id }.Any(n => n.Contains(filter, StringComparison.OrdinalIgnoreCase))) continue;
                var role = Text(person["role"]);
                var state = Text(person["status"]);
                var at = DateTimeOffset.FromUnixTimeSeconds((long?)person["requested_at"] ?? 0).ToLocalTime();
                var blocks = new StackPanel
                {
                    Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = game.Length == 0 ? discord : $"{game} ({discord})",
                            FontSize = 16, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = $"{state} · {role} · Requested {at:g}", Foreground = Look.Brush(Look.Dim), FontSize = 12 },
                    }
                };
                var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
                if (role != "owner" && id != Text(Account?["discord_id"]) && (role != "admin" || Owner))
                {
                    var actions = state switch
                    {
                        "pending" => new[] { ("Approve", "approve"), ("Decline", "reject") },
                        "approved" when Owner => new[] { ("Ban", "ban"), role == "admin" ? ("Remove admin", "demote") : ("Make admin", "promote") },
                        "approved" => new[] { ("Ban", "ban") },
                        _ => new[] { ("Approve", "approve"), ("Reopen", "reopen") }
                    };
                    foreach (var (label, action) in actions)
                        buttons.Children.Add(Look.Secondary(label, action is "ban" or "reject" ? Look.Close : Look.Check,
                            () => _ = Change(id, action)));
                }
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16, Children = { blocks, buttons } };
                Grid.SetColumn(buttons, 1);
                rows.Children.Add(new Border { Background = Look.Brush(Look.Raised), Padding = new Thickness(14, 11),
                    CornerRadius = new CornerRadius(10), Child = line });
            }
            if (rows.Children.Count == 0)
                rows.Children.Add(new TextBlock { Text = filter.Length == 0 ? "No players in this list." : "No matches.", Foreground = Look.Brush(Look.Dim) });
        }

        async Task Load()
        {
            entries = await Send("/api/access/players") as JsonArray ?? [];
            Render();
        }

        async Task Change(string? id = null, string? action = null)
        {
            if (busy) return;
            busy = true;
            rows.IsEnabled = false;
            try
            {
                if (id != null && action != null)
                    await Send("/api/access/players", new() { ["discord_id"] = id, ["action"] = action });
                await Load();
                status.Text = "";
            }
            catch (Exception) { status.Text = "Couldn't update the player list. Try Refresh."; }
            finally { rows.IsEnabled = true; busy = false; }
        }

        foreach (var title in titles) tabs.Items.Add(new TabItem { Header = title });
        tabs.SelectedIndex = 0;
        tabs.SelectionChanged += (_, _) => Render();
        search.TextChanged += (_, _) => Render();
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
            Children = { search, Look.Secondary("Refresh", Look.Refresh, () => _ = Change()) } };
        var top = new StackPanel { Spacing = 12,
            Children = { new TextBlock { Text = "Players", FontSize = 30, FontWeight = FontWeight.Bold }, tools, tabs, status } };
        DockPanel.SetDock(top, Dock.Top);
        var page = new DockPanel { Children = { top, new ScrollViewer { Content = rows } } };
        _ = Change();
        return page;
    }
}
