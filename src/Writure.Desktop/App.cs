using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Writure.Desktop.Launcher;
using Writure.Infrastructure.Storage;

namespace Writure.Desktop;

public sealed class App : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var index = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Writure", "recent-projects.json");
            desktop.MainWindow = new LauncherWindow(new JsonProjectStore(), new RecentProjects(index));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
