using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using BringHub.Core;
using BringHub.ViewModels;

namespace BringHub;

public partial class App : Application
{
    internal static LaunchResult? StartupLaunchContext { get; set; }
    internal static string? StartupTargetPath { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainWindowViewModel(
                BringPaths.Default,
                StartupLaunchContext,
                StartupTargetPath);

            desktop.MainWindow = new MainWindow
            {
                DataContext = vm,
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
