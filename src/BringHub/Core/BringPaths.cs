using System.Runtime.InteropServices;

namespace BringHub.Core;

public sealed class BringPaths
{
    public static BringPaths Default { get; } = new();

    public string BringHomeDir { get; }
    public string HubInstallDir { get; }
    public string HubExePath { get; }
    public string SdkRootDir { get; }
    public string HubStateFilePath { get; }
    public string DefaultProjectsDir { get; }
    public string CurrentRid { get; }

    public BringPaths(
        string? bringHomeOverride = null,
        string? hubStateDirOverride = null,
        string? defaultProjectsDirOverride = null,
        string? ridOverride = null)
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            userProfile = Environment.CurrentDirectory;
        }

        BringHomeDir = Path.GetFullPath(
            string.IsNullOrWhiteSpace(bringHomeOverride)
                ? Path.Combine(userProfile, ".bring")
                : bringHomeOverride);

        HubInstallDir = Path.Combine(BringHomeDir, "hub");
        HubExePath = Path.Combine(HubInstallDir, GetExeName("BringHub"));
        SdkRootDir = Path.Combine(BringHomeDir, "sdk");

        string stateDir = string.IsNullOrWhiteSpace(hubStateDirOverride)
            ? ResolveDefaultStateDir(userProfile)
            : Path.GetFullPath(hubStateDirOverride);
        HubStateFilePath = Path.Combine(stateDir, "hub_state.json");

        DefaultProjectsDir = Path.GetFullPath(
            string.IsNullOrWhiteSpace(defaultProjectsDirOverride)
                ? Path.Combine(userProfile, "BringProjects")
                : defaultProjectsDirOverride);

        CurrentRid = string.IsNullOrWhiteSpace(ridOverride)
            ? GetCurrentRid()
            : ridOverride;
    }

    public string GetSdkDir(string tagOrVersion)
    {
        string tag = ValidateAndFormatTag(tagOrVersion);
        return Path.Combine(SdkRootDir, tag);
    }

    public string GetEditorDir(string tagOrVersion)
    {
        return Path.Combine(GetSdkDir(tagOrVersion), "editor");
    }

    public string GetEditorExePath(string tagOrVersion)
    {
        return Path.Combine(GetEditorDir(tagOrVersion), GetExeName("BringEditor"));
    }

    public string GetPackerExePath(string tagOrVersion)
    {
        return Path.Combine(GetEditorDir(tagOrVersion), GetExeName("BringPacker"));
    }

    public static string GetExeName(string baseName)
    {
        return OperatingSystem.IsWindows() ? $"{baseName}.exe" : baseName;
    }

    public static string GetCurrentRid()
    {
        if (OperatingSystem.IsWindows())
        {
            return "win-x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            return RuntimeInformation.OSArchitecture == Architecture.Arm64
                ? "osx-arm64"
                : "osx-x64";
        }

        return "linux-x64";
    }

    public static string NormalizeDirectoryPath(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        if (full.Length > root.Length)
        {
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return full;
    }

    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    public static StringComparer PathComparer =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private static string ResolveDefaultStateDir(string userProfile)
    {
        if (OperatingSystem.IsWindows())
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                return Path.Combine(localAppData, "BringHub");
            }

            return Path.Combine(userProfile, "AppData", "Local", "BringHub");
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(userProfile, "Library", "Application Support", "BringHub");
        }

        string? xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdgConfig))
        {
            return Path.Combine(xdgConfig, "BringHub");
        }

        return Path.Combine(userProfile, ".config", "BringHub");
    }

    private static string ValidateAndFormatTag(string tagOrVersion)
    {
        string tag = BringProjectManifest.FormatTag(tagOrVersion);
        if (string.IsNullOrWhiteSpace(tag))
        {
            throw new ArgumentException("Engine version tag cannot be empty.", nameof(tagOrVersion));
        }

        if (tag.Contains("..", StringComparison.Ordinal) ||
            tag.Contains('/', StringComparison.Ordinal) ||
            tag.Contains('\\', StringComparison.Ordinal) ||
            tag.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"Invalid engine version tag '{tagOrVersion}'.", nameof(tagOrVersion));
        }

        return tag;
    }
}
