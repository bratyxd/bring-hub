using Avalonia;
using BringHub.Core;

namespace BringHub;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        CliParseResult parsed = CliDispatcher.Parse(args);
        switch (parsed.Kind)
        {
            case CliCommandKind.ShowVersion:
                Console.WriteLine($"BringHub {HubVersion.Version}");
                return 0;

            case CliCommandKind.ShowHelp:
                Console.WriteLine(CliDispatcher.HelpText);
                return 0;

            case CliCommandKind.Error:
                Console.Error.WriteLine(parsed.ErrorMessage);
                return 1;

            case CliCommandKind.RegisterBproj:
            {
                string exePath = OsIntegrationService.GetCurrentExecutablePath() ?? BringPaths.Default.HubExePath;
                bool ok = OsIntegrationService.RegisterBprojAssociation(exePath, out string message);
                Console.WriteLine(message);
                return ok ? 0 : 1;
            }

            case CliCommandKind.FastLaunchProject when !string.IsNullOrWhiteSpace(parsed.TargetPath):
            {
                var paths = BringPaths.Default;
                var stateStore = new HubStateStore(paths);
                var launcher = new EditorLauncherService(paths);
                if (CliDispatcher.TryFastLaunch(parsed.TargetPath, stateStore, launcher, out LaunchResult launchResult))
                {
                    return 0;
                }

                App.StartupLaunchContext = launchResult;
                break;
            }

            case CliCommandKind.OpenHub when !string.IsNullOrWhiteSpace(parsed.TargetPath):
            {
                App.StartupTargetPath = parsed.TargetPath;
                break;
            }
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
