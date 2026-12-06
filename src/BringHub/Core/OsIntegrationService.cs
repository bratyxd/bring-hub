using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace BringHub.Core;

public static class OsIntegrationService
{
    private const string ProgId = "BringEngine.Project";
    private const string FriendlyTypeName = "Bring Engine Project";
    private const uint ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    public static string? GetCurrentExecutablePath()
    {
        string? procPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(procPath) || !File.Exists(procPath))
        {
            return null;
        }

        string fileName = Path.GetFileNameWithoutExtension(procPath);
        if (fileName.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Path.GetFullPath(procPath);
    }

    public static bool RegisterBprojAssociation(string hubExePath, out string message)
    {
        if (string.IsNullOrWhiteSpace(hubExePath))
        {
            message = "BringHub executable path cannot be empty.";
            return false;
        }

        string fullExe = Path.GetFullPath(hubExePath);
        if (OperatingSystem.IsWindows())
        {
            return RegisterWindowsBproj(fullExe, out message);
        }

        if (OperatingSystem.IsLinux())
        {
            return RegisterLinuxBproj(fullExe, out message);
        }

        if (OperatingSystem.IsMacOS())
        {
            message = "macOS .bproj double-click registration uses the BringHub.app bundle Info.plist (CFBundleDocumentTypes).";
            return false;
        }

        message = "Unsupported operating system for .bproj registration.";
        return false;
    }

    public static bool IsBprojAssociationRegistered(out string registeredCommand)
    {
        registeredCommand = string.Empty;

        if (OperatingSystem.IsWindows())
        {
            return IsWindowsBprojRegistered(out registeredCommand);
        }

        if (OperatingSystem.IsLinux())
        {
            return IsLinuxBprojRegistered(out registeredCommand);
        }

        return false;
    }

    public static bool InstallSelfToBringHubDir(
        out string installedExePath,
        out string message,
        BringPaths? paths = null)
    {
        paths ??= BringPaths.Default;
        installedExePath = paths.HubExePath;

        string? currentExe = GetCurrentExecutablePath();
        if (string.IsNullOrWhiteSpace(currentExe))
        {
            message = "Cannot self-install while running under 'dotnet'. Build or publish BringHub first and run the BringHub executable.";
            return false;
        }

        try
        {
            Directory.CreateDirectory(paths.HubInstallDir);
            string normalizedCurrent = Path.GetFullPath(currentExe);
            string normalizedTarget = Path.GetFullPath(paths.HubExePath);

            if (!string.Equals(normalizedCurrent, normalizedTarget, BringPaths.PathComparison))
            {
                string srcDir = Path.GetDirectoryName(normalizedCurrent) ?? Environment.CurrentDirectory;
                bool isFrameworkOrNonSingleFile = File.Exists(Path.Combine(srcDir, "BringHub.dll"));

                if (isFrameworkOrNonSingleFile)
                {
                    CopyDirectoryContents(srcDir, paths.HubInstallDir);
                }
                else
                {
                    File.Copy(normalizedCurrent, normalizedTarget, overwrite: true);
                }

                if (!OperatingSystem.IsWindows())
                {
                    UnixFileMode mode = File.GetUnixFileMode(normalizedTarget);
                    File.SetUnixFileMode(
                        normalizedTarget,
                        mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                }
            }

            bool assocOk = RegisterBprojAssociation(normalizedTarget, out string assocMsg);
            string shortcutMsg = string.Empty;

            if (OperatingSystem.IsWindows())
            {
                bool shortcutOk = TryCreateWindowsStartMenuShortcut(normalizedTarget, paths.HubInstallDir, out string scErr);
                shortcutMsg = shortcutOk ? " Start Menu shortcut created." : $" (Start Menu shortcut warning: {scErr})";
            }

            installedExePath = normalizedTarget;
            message = assocOk
                ? $"Installed BringHub to {normalizedTarget} and registered .bproj double-click.{shortcutMsg}"
                : $"Installed BringHub to {normalizedTarget}.{shortcutMsg} ({assocMsg})";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Failed to install BringHub to {paths.HubInstallDir}: {ex.Message}";
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool RegisterWindowsBproj(string fullExe, out string message)
    {
        try
        {
            using (RegistryKey extKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.bproj"))
            {
                extKey.SetValue(null, ProgId, RegistryValueKind.String);
            }

            using (RegistryKey progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
            {
                progKey.SetValue(null, FriendlyTypeName, RegistryValueKind.String);

                using (RegistryKey iconKey = progKey.CreateSubKey("DefaultIcon"))
                {
                    iconKey.SetValue(null, $"\"{fullExe}\",0", RegistryValueKind.String);
                }

                using (RegistryKey cmdKey = progKey.CreateSubKey(@"shell\open\command"))
                {
                    cmdKey.SetValue(null, $"\"{fullExe}\" \"%1\"", RegistryValueKind.String);
                }
            }

            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
            message = $"Registered .bproj double-click in HKCU\\Software\\Classes -> \"{fullExe}\" \"%1\"";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Failed to register .bproj association: {ex.Message}";
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsWindowsBprojRegistered(out string registeredCommand)
    {
        registeredCommand = string.Empty;
        try
        {
            using RegistryKey? extKey = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.bproj");
            string? progId = extKey?.GetValue(null) as string;
            if (!string.Equals(progId, ProgId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            using RegistryKey? cmdKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command");
            string? cmd = cmdKey?.GetValue(null) as string;
            if (string.IsNullOrWhiteSpace(cmd))
            {
                return false;
            }

            registeredCommand = cmd;
            return true;
        }
        catch
        {
            return false;
        }
    }

    [SupportedOSPlatform("linux")]
    private static bool RegisterLinuxBproj(string fullExe, out string message)
    {
        try
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string xdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share");
            string appsDir = Path.Combine(xdgData, "applications");
            string mimeDir = Path.Combine(xdgData, "mime");
            string mimePkgDir = Path.Combine(mimeDir, "packages");

            Directory.CreateDirectory(appsDir);
            Directory.CreateDirectory(mimePkgDir);

            string desktopPath = Path.Combine(appsDir, "bring-hub.desktop");
            string desktopEntry =
                $"""
                [Desktop Entry]
                Type=Application
                Name=Bring Hub
                Comment=Bring Engine Project & SDK Hub
                Exec="{fullExe}" %f
                Terminal=false
                Categories=Development;IDE;
                MimeType=application/x-bring-project;
                """.Replace("\r\n", "\n") + "\n";
            BringProjectManifest.WriteAllTextAtomic(desktopPath, desktopEntry);

            string mimeXmlPath = Path.Combine(mimePkgDir, "bring-bproj.xml");
            string mimeXml =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
                  <mime-type type="application/x-bring-project">
                    <comment>Bring Engine Project</comment>
                    <glob pattern="*.bproj"/>
                  </mime-type>
                </mime-info>
                """.Replace("\r\n", "\n") + "\n";
            BringProjectManifest.WriteAllTextAtomic(mimeXmlPath, mimeXml);

            TryRunHelper("update-mime-database", [mimeDir]);
            TryRunHelper("xdg-mime", ["default", "bring-hub.desktop", "application/x-bring-project"]);

            message = $"Registered .bproj MIME & desktop entry at {desktopPath}";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Failed to register Linux .bproj association: {ex.Message}";
            return false;
        }
    }

    [SupportedOSPlatform("linux")]
    private static bool IsLinuxBprojRegistered(out string registeredCommand)
    {
        registeredCommand = string.Empty;
        try
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string xdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share");
            string desktopPath = Path.Combine(xdgData, "applications", "bring-hub.desktop");
            string mimeXmlPath = Path.Combine(xdgData, "mime", "packages", "bring-bproj.xml");
            if (!File.Exists(desktopPath) || !File.Exists(mimeXmlPath))
            {
                return false;
            }

            foreach (string line in File.ReadLines(desktopPath))
            {
                if (line.StartsWith("Exec=", StringComparison.Ordinal))
                {
                    registeredCommand = line["Exec=".Length..].Trim();
                    return !string.IsNullOrWhiteSpace(registeredCommand);
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryCreateWindowsStartMenuShortcut(string targetExe, string workingDir, out string error)
    {
        error = string.Empty;
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string programsDir = Path.Combine(appData, "Microsoft", "Windows", "Start Menu", "Programs");
            Directory.CreateDirectory(programsDir);
            string lnkPath = Path.Combine(programsDir, "Bring Hub.lnk");

            var psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };

            psi.Environment["BRING_HUB_EXE"] = targetExe;
            psi.Environment["BRING_HUB_DIR"] = workingDir;
            psi.Environment["BRING_HUB_LNK"] = lnkPath;

            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(
                "$ws = New-Object -ComObject WScript.Shell; " +
                "$sc = $ws.CreateShortcut($env:BRING_HUB_LNK); " +
                "$sc.TargetPath = $env:BRING_HUB_EXE; " +
                "$sc.WorkingDirectory = $env:BRING_HUB_DIR; " +
                "$sc.IconLocation = \"$env:BRING_HUB_EXE,0\"; " +
                "$sc.Description = 'Bring Engine Project & SDK Hub'; " +
                "$sc.Save()");

            using Process? proc = Process.Start(psi);
            if (proc == null)
            {
                error = "Could not start PowerShell.";
                return false;
            }

            proc.WaitForExit(15000);
            if (proc.ExitCode != 0)
            {
                error = proc.StandardError.ReadToEnd().Trim();
                return false;
            }

            return File.Exists(lnkPath);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void CopyDirectoryContents(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string target = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string targetSub = Path.Combine(destDir, Path.GetFileName(subDir));
            CopyDirectoryContents(subDir, targetSub);
        }
    }

    private static void TryRunHelper(string fileName, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using Process? proc = Process.Start(psi);
            proc?.WaitForExit(10000);
        }
        catch
        {
            // Optional desktop environment tool may not be installed on headless Linux
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
