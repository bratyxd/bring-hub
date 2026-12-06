using BringHub.Core;

namespace BringHub.Tests;

internal sealed class TempDirScope : IDisposable
{
    public string Root { get; }

    public TempDirScope(string prefix = "bringhub-test")
    {
        Root = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
    }

    public string CreateSubDir(params string[] segments)
    {
        string path = Path.Combine([Root, .. segments]);
        Directory.CreateDirectory(path);
        return path;
    }

    public string WriteFile(string relativePath, string content)
    {
        string path = Path.Combine(Root, relativePath);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, content);
        return path;
    }

    public string CreateFakeExecutable(string relativeBasePath)
    {
        string fileName = BringPaths.GetExeName(Path.GetFileName(relativeBasePath));
        string? dirPart = Path.GetDirectoryName(relativeBasePath);
        string path = string.IsNullOrEmpty(dirPart)
            ? Path.Combine(Root, fileName)
            : Path.Combine(Root, dirPart, fileName);

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, "#!/bin/sh\necho ok\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
