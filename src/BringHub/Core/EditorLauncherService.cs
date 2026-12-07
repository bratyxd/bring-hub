using System.Diagnostics;

namespace BringHub.Core;

public enum LaunchOutcome
{
    Launched,
    MissingEditor,
    MissingSdk,
    Error,
}

public sealed record LaunchResult(
    LaunchOutcome Outcome,
    string Message,
    string? RequiredTag = null,
    string? ProjectDir = null,
    string? BprojPath = null,
    BringProjectManifest? Manifest = null);

public sealed class EditorLauncherService
{
    private readonly BringPaths _paths;
    private readonly Func<ProcessStartInfo, bool> _startProcess;

    public EditorLauncherService(
        BringPaths? paths = null,
        Func<ProcessStartInfo, bool>? processStarter = null)
    {
        _paths = paths ?? BringPaths.Default;
        _startProcess = processStarter ?? DefaultStartProcess;
    }

    public LaunchResult LaunchEditorForProject(
        string projectDirOrBproj,
        string? overrideTag,
        out string error)
    {
        error = string.Empty;

        if (!TryResolveProject(projectDirOrBproj, out string projectDir, out string? bprojPath, out BringProjectManifest? manifest, out string resolveErr))
        {
            error = resolveErr;
            return new LaunchResult(LaunchOutcome.Error, resolveErr);
        }

        string rawVersion = !string.IsNullOrWhiteSpace(overrideTag)
            ? overrideTag
            : manifest!.EngineVersion;
        string tag = BringProjectManifest.FormatTag(rawVersion);

        if (string.IsNullOrWhiteSpace(tag))
        {
            if (!string.IsNullOrWhiteSpace(rawVersion))
            {
                error = $"Invalid engine_version '{rawVersion}' for project '{manifest!.Name}'.";
                return new LaunchResult(
                    LaunchOutcome.Error,
                    error,
                    RequiredTag: null,
                    ProjectDir: projectDir,
                    BprojPath: bprojPath,
                    Manifest: manifest);
            }

            error = $"Project '{manifest!.Name}' does not specify an engine_version. Select an installed engine version in Bring Hub.";
            return new LaunchResult(
                LaunchOutcome.MissingSdk,
                error,
                RequiredTag: null,
                ProjectDir: projectDir,
                BprojPath: bprojPath,
                Manifest: manifest);
        }

        string sdkDir;
        string editorExe;
        try
        {
            sdkDir = _paths.GetSdkDir(tag);
            editorExe = _paths.GetEditorExePath(tag);
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return new LaunchResult(
                LaunchOutcome.Error,
                error,
                RequiredTag: tag,
                ProjectDir: projectDir,
                BprojPath: bprojPath,
                Manifest: manifest);
        }

        bool hasSdk = File.Exists(Path.Combine(sdkDir, "src", "BringEngine", "BringEngine.csproj"));
        bool hasEditor = File.Exists(editorExe);

        if (!hasEditor)
        {
            if (!hasSdk)
            {
                error = $"Bring Engine {tag} is not installed (expected under {sdkDir}).";
                return new LaunchResult(
                    LaunchOutcome.MissingSdk,
                    error,
                    RequiredTag: tag,
                    ProjectDir: projectDir,
                    BprojPath: bprojPath,
                    Manifest: manifest);
            }

            error = $"BringEditor for {tag} is not installed yet (expected {editorExe}).";
            return new LaunchResult(
                LaunchOutcome.MissingEditor,
                error,
                RequiredTag: tag,
                ProjectDir: projectDir,
                BprojPath: bprojPath,
                Manifest: manifest);
        }

        List<string> args = BuildEditorArguments(projectDir, bprojPath, manifest!, tag);

        var psi = new ProcessStartInfo
        {
            FileName = editorExe,
            WorkingDirectory = projectDir,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        try
        {
            if (!_startProcess(psi))
            {
                error = $"Failed to start BringEditor process: {editorExe}";
                return new LaunchResult(
                    LaunchOutcome.Error,
                    error,
                    RequiredTag: tag,
                    ProjectDir: projectDir,
                    BprojPath: bprojPath,
                    Manifest: manifest);
            }
        }
        catch (Exception ex)
        {
            error = $"Failed to launch BringEditor ({tag}): {ex.Message}";
            return new LaunchResult(
                LaunchOutcome.Error,
                error,
                RequiredTag: tag,
                ProjectDir: projectDir,
                BprojPath: bprojPath,
                Manifest: manifest);
        }

        return new LaunchResult(
            LaunchOutcome.Launched,
            $"Launched BringEditor {tag} for '{manifest!.Name}'.",
            RequiredTag: tag,
            ProjectDir: projectDir,
            BprojPath: bprojPath,
            Manifest: manifest);
    }

    public static List<string> BuildEditorArguments(
        string projectDir,
        string? bprojPath,
        BringProjectManifest manifest,
        string targetTag)
    {
        List<string> args = [];

        if (!string.IsNullOrWhiteSpace(bprojPath) &&
            File.Exists(bprojPath) &&
            BringProjectManifest.SupportsBprojPositionalArg(targetTag))
        {
            args.Add(Path.GetFullPath(bprojPath));
            return args;
        }

        args.Add("--project");
        args.Add(BringPaths.NormalizeDirectoryPath(projectDir));

        if (!string.IsNullOrWhiteSpace(manifest.DefaultWorkspace))
        {
            args.Add("--workspace");
            args.Add(manifest.DefaultWorkspace.Trim());
        }

        if (!string.IsNullOrWhiteSpace(manifest.StartupScene) &&
            BringProjectManifest.TryResolveProjectPath(projectDir, manifest.StartupScene, out string scenePath) &&
            File.Exists(scenePath))
        {
            args.Add("--open");
            args.Add(scenePath);
        }

        string? gameExe = BringProjectManifest.DetectGameExe(projectDir, manifest);
        if (!string.IsNullOrWhiteSpace(gameExe))
        {
            args.Add("--game-exe");
            args.Add(gameExe);
        }

        return args;
    }

    public bool LaunchGame(string projectDir, BringProjectManifest manifest, out string error)
    {
        error = string.Empty;
        string? exePath = BringProjectManifest.DetectGameExe(projectDir, manifest);
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            string expectedHint = !string.IsNullOrWhiteSpace(manifest.GameExe)
                ? $"expected {manifest.GameExe} or dist/"
                : "expected a published executable under dist/";
            error = $"No built game executable found under '{projectDir}' ({expectedHint}).";
            return false;
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? projectDir,
            UseShellExecute = false,
        };

        try
        {
            if (!_startProcess(psi))
            {
                error = $"Failed to launch game executable: {exePath}";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to launch game: {ex.Message}";
            return false;
        }
    }

    public static bool OpenInFileExplorer(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return false;
        }

        string fullDir = BringPaths.NormalizeDirectoryPath(dir);
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            psi = new ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(fullDir);
        }
        else if (OperatingSystem.IsMacOS())
        {
            psi = new ProcessStartInfo("open")
            {
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(fullDir);
        }
        else
        {
            psi = new ProcessStartInfo("xdg-open")
            {
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(fullDir);
        }

        try
        {
            using Process? proc = Process.Start(psi);
            return proc != null;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryResolveProject(
        string projectDirOrBproj,
        out string projectDir,
        out string? bprojPath,
        out BringProjectManifest? manifest,
        out string error)
    {
        projectDir = string.Empty;
        bprojPath = null;
        manifest = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(projectDirOrBproj))
        {
            error = "Project path is empty.";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(projectDirOrBproj);
        }
        catch (Exception ex)
        {
            error = $"Invalid project path '{projectDirOrBproj}': {ex.Message}";
            return false;
        }

        if (File.Exists(fullPath))
        {
            if (!fullPath.EndsWith(".bproj", StringComparison.OrdinalIgnoreCase))
            {
                error = $"Expected a .bproj file or project directory, got '{fullPath}'.";
                return false;
            }

            if (!BringProjectManifest.TryLoadFromFile(fullPath, out manifest, out error))
            {
                return false;
            }

            bprojPath = fullPath;
            projectDir = BringPaths.NormalizeDirectoryPath(Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory);
            return true;
        }

        if (Directory.Exists(fullPath))
        {
            projectDir = BringPaths.NormalizeDirectoryPath(fullPath);
            string? foundBproj = BringProjectManifest.FindInDirectory(projectDir);
            if (foundBproj != null)
            {
                if (!BringProjectManifest.TryLoadFromFile(foundBproj, out manifest, out error))
                {
                    return false;
                }

                bprojPath = foundBproj;
                return true;
            }

            if (BringProjectManifest.DetectLegacyProject(projectDir, out manifest) && manifest != null)
            {
                bprojPath = null;
                return true;
            }

            error = $"No .bproj or Bring Engine project files found in '{projectDir}'.";
            return false;
        }

        error = $"Project path does not exist: '{fullPath}'.";
        return false;
    }

    private static bool DefaultStartProcess(ProcessStartInfo psi)
    {
        using Process? proc = Process.Start(psi);
        return proc != null;
    }
}
