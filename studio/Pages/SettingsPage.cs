using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ExcaliburStudio;

public sealed record SettingsView(
    string? Game, string? Installed, string? Latest, string? OfficialInstalled, string? LatestOfficial, string? LatestApp,
    bool AppUpdateShown, bool EverythingArmed,
    Action Locate, Action UseOriginal, Action CopyFromSteam, Action Remove, Action RemoveOfficial, Action AppNotes,
    Action RemoveEverything, bool Separate = false, bool SeparateArmed = false, Action? DeleteSeparate = null);

public sealed class SettingsPage : UserControl
{
    public SettingsPage(SettingsView v)
    {
        var excaliburSub = v.Latest == null ? "" : v.Installed == v.Latest ? Localization.Text("Up to date") : Localization.Format($"Latest {v.Latest}");
        var remove = Look.Secondary(Localization.Text("Remove"), Look.Trash, v.Remove);
        remove.IsVisible = v.Installed != null && !v.Separate;
        var officialSub = v.LatestOfficial == null ? "" : v.OfficialInstalled == v.LatestOfficial ? Localization.Text("Up to date") : Localization.Format($"Latest {v.LatestOfficial}");
        var removeOfficial = Look.Secondary(Localization.Text("Remove"), Look.Trash, v.RemoveOfficial);
        removeOfficial.IsVisible = v.OfficialInstalled != null && (!v.Separate || v.Installed != null);
        var appSub = v.LatestApp == null ? "" : v.AppUpdateShown ? Localization.Format($"Update to {v.LatestApp}") : Localization.Text("Up to date");
        var gameButtons = MainWindow.Row(
            Look.Secondary(Localization.Text("Change"), Look.Folder, v.Locate), Look.Secondary(Localization.Text("Open"), Look.Folder, () => Ui.Open(v.Game, missing: Localization.Text("Brawlhalla wasn't found. Use Change to pick its folder."))));
        if (!v.Separate) gameButtons.Children.Add(Look.Secondary(Localization.Text("Use original game"), Look.Folder, v.UseOriginal));
        if (GameFinder.IsSteamInstall(v.Game)) gameButtons.Children.Add(Look.Secondary(Localization.Text("Separate copy"), Look.Download, v.CopyFromSteam));
        if (v.Separate && v.DeleteSeparate != null)
            gameButtons.Children.Add(Look.Secondary(v.SeparateArmed ? Localization.Text("Click again to delete") : Localization.Text("Delete separate install"), Look.Trash, v.DeleteSeparate));
        var everything = Look.Secondary(v.EverythingArmed ? Localization.Text("Click again to remove everything") : Localization.Text("Remove everything"), Look.Trash, v.RemoveEverything);
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 16, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left,
                Children =
                {
                    new TextBlock { Text = Localization.Text("Settings"), FontSize = 30, FontWeight = FontWeight.Bold, Foreground = Look.Brush(Look.Text) },
                    Look.Card("Brawlhalla", Look.Folder, new TextBlock { Text = v.Game ?? Localization.Text("Not found") },
                        new TextBlock { Text = v.Separate ? Localization.Text("Separate install. Steam's folder isn't touched.") : "" }, gameButtons),
                    Look.Card("Excalibur", Look.Tag, new TextBlock { Text = MainWindow.InstalledText(v.Installed) }, new TextBlock { Text = excaliburSub },
                        MainWindow.Row(remove)),
                    EngineKit.OfficialPaused
                        ? Look.Card(Localization.Text("Official servers"), Look.Tag, new TextBlock { Text = Localization.Text("Paused") },
                            new TextBlock { Text = Localization.Text("Official servers are paused for now. Excalibur works as usual.") })
                        : Look.Card(Localization.Text("Official servers"), Look.Tag, new TextBlock { Text = MainWindow.InstalledText(v.OfficialInstalled) },
                            new TextBlock { Text = officialSub }, MainWindow.Row(removeOfficial)),
                    Look.Card(Localization.Text("App"), Look.Tag, new TextBlock { Text = Releases.AppVersion ?? Localization.Text("Development build") }, new TextBlock { Text = appSub },
                        MainWindow.Row(Look.Secondary(Localization.Text("What's new"), Look.Logs, v.AppNotes))),
                    Look.Card(Localization.Text("App data"), Look.Folder, new TextBlock { Text = EngineKit.Home }, new TextBlock(),
                        MainWindow.Row(Look.Secondary(Localization.Text("Open"), Look.Folder, () => Ui.Open(EngineKit.Home, create: true)))),
                    Look.Card(Localization.Text("Remove everything"), Look.Trash, new TextBlock { Text = Localization.Text("Excalibur, its saves and its files") },
                        new TextBlock { Text = v.Separate ? Localization.Text("The separate install is deleted. Your server's data is deleted too.") : Localization.Text("The game goes back to Steam's own. Your server's data is deleted too.") }, MainWindow.Row(everything)),
                },
            },
        };
    }
}