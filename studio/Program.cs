using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace ExcaliburStudio;

public static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
}

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            FolderMigration.MoveStudioFiles();
            FolderMigration.PruneEngineIndex();
            FolderMigration.MoveBuildFolders();
            var access = LauncherAccess.Create();
            if (access == null)
            {
                var window = new Window
                {
                    Title = Localization.Text("Excalibur · Sign in"),
                    Width = SignInScreen.WindowWidth, Height = SignInScreen.WindowHeight,
                    MinWidth = SignInScreen.WindowMinWidth, MinHeight = SignInScreen.WindowMinHeight,
                };
                window.Content = Localization.WithSelector(window, new SignInScreen(GameFinder.SteamInstall(), configured: false));
                desktop.MainWindow = window;
            }
            else desktop.MainWindow = new MainWindow(Project.Find(), access);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
