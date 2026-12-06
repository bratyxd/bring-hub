namespace BringHub.Core;

public enum CliCommandKind
{
    OpenHub,
    FastLaunchProject,
    RegisterBproj,
    ShowVersion,
    ShowHelp,
    Error,
}

public sealed record CliParseResult(
    CliCommandKind Kind,
    string? TargetPath = null,
    bool ForceHub = false,
    string? ErrorMessage = null);

public static class CliDispatcher
{
    public static string HelpText =>
        $"""
        Bring Hub v{HubVersion.Version} - Cross-Platform Project & SDK Launcher for Bring Engine

        Usage:
          BringHub                          Open the Bring Hub GUI
          BringHub <file.bproj|project-dir> Fast-launch BringEditor for the project's engine version
          BringHub --hub [path]             Force open the Bring Hub GUI (optionally highlighting a project)
          BringHub --register-bproj         Register .bproj double-click association for the current user
          BringHub --version                Print version and exit
          BringHub --help                   Show this help message
        """;

    public static CliParseResult Parse(string[] args)
    {
        if (args == null || args.Length == 0)
        {
            return new CliParseResult(CliCommandKind.OpenHub);
        }

        bool forceHub = false;
        string? targetPath = null;

        foreach (string raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string arg = raw.Trim();
            if (arg is "--help" or "-h" or "/?")
            {
                return new CliParseResult(CliCommandKind.ShowHelp);
            }

            if (arg is "--version" or "-v")
            {
                return new CliParseResult(CliCommandKind.ShowVersion);
            }

            if (arg.Equals("--register-bproj", StringComparison.OrdinalIgnoreCase))
            {
                return new CliParseResult(CliCommandKind.RegisterBproj);
            }

            if (arg.Equals("--hub", StringComparison.OrdinalIgnoreCase))
            {
                forceHub = true;
                continue;
            }

            if (arg.StartsWith('-'))
            {
                return new CliParseResult(
                    CliCommandKind.Error,
                    ErrorMessage: $"Unrecognized option '{arg}'. Run 'BringHub --help' for usage.");
            }

            if (targetPath != null)
            {
                return new CliParseResult(
                    CliCommandKind.Error,
                    ErrorMessage: $"Unexpected extra argument '{arg}'. Expected at most one project path.");
            }

            targetPath = arg;
        }

        if (targetPath != null && !forceHub)
        {
            return new CliParseResult(CliCommandKind.FastLaunchProject, TargetPath: targetPath, ForceHub: false);
        }

        return new CliParseResult(CliCommandKind.OpenHub, TargetPath: targetPath, ForceHub: forceHub);
    }

    public static bool TryFastLaunch(
        string targetPath,
        HubStateStore stateStore,
        EditorLauncherService launcher,
        out LaunchResult result)
    {
        ArgumentNullException.ThrowIfNull(stateStore);
        ArgumentNullException.ThrowIfNull(launcher);

        result = launcher.LaunchEditorForProject(targetPath, overrideTag: null, out _);
        if (result.Outcome != LaunchOutcome.Launched)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(result.ProjectDir) && result.Manifest != null)
        {
            try
            {
                HubState state = stateStore.Load();
                HubStateStore.UpsertProject(
                    state,
                    result.ProjectDir,
                    result.Manifest,
                    result.BprojPath,
                    touchLastOpened: true);
                stateStore.Save(state);
            }
            catch
            {
                // Never fail a successful fast-launch because of a transient state-file write error
            }
        }

        return true;
    }
}
