using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;

namespace BringHub.Core;

public sealed record InstalledSdkInfo(
    string Tag,
    string Version,
    string SdkPath,
    string EditorDir,
    string EditorExePath,
    bool HasSdk,
    bool HasEditor,
    bool HasEditorSource,
    long SizeBytes);

public sealed record RemoteReleaseInfo(
    string Tag,
    string Version,
    string Name,
    DateTimeOffset? PublishedAt,
    string? SdkZipUrl,
    string? EditorZipUrl,
    string HtmlUrl,
    bool IsPrerelease);

public sealed record InstallProgress(
    string Stage,
    double Fraction,
    string Detail);

public sealed class SdkInstallService
{
    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private readonly BringPaths _paths;
    private readonly HttpClient _http;

    public SdkInstallService(BringPaths? paths = null, HttpClient? httpClient = null)
    {
        _paths = paths ?? BringPaths.Default;
        _http = httpClient ?? SharedHttpClient;
    }

    public List<InstalledSdkInfo> ListInstalledSdks(bool computeSizes = true)
    {
        List<InstalledSdkInfo> list = [];
        if (!Directory.Exists(_paths.SdkRootDir))
        {
            return list;
        }

        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(_paths.SdkRootDir);
        }
        catch (IOException)
        {
            return list;
        }

        foreach (string dir in dirs)
        {
            string folderName = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(folderName))
            {
                continue;
            }

            string engineCsproj = Path.Combine(dir, "src", "BringEngine", "BringEngine.csproj");
            string editorDir = Path.Combine(dir, "editor");
            string editorExe = Path.Combine(editorDir, BringPaths.GetExeName("BringEditor"));
            string editorCsproj = Path.Combine(dir, "tools", "BringEditor", "BringEditor.csproj");

            bool hasSdk = File.Exists(engineCsproj);
            bool hasEditor = File.Exists(editorExe);
            bool hasEditorSource = File.Exists(editorCsproj);

            if (!folderName.StartsWith('v') && !folderName.StartsWith('V') && !hasSdk && !hasEditor)
            {
                continue;
            }

            string version = BringProjectManifest.NormalizeVersion(folderName);
            string tag = BringProjectManifest.FormatTag(folderName);
            if (string.IsNullOrEmpty(tag))
            {
                tag = folderName;
                version = folderName;
            }

            long sizeBytes = computeSizes ? ComputeDirectorySizeSafe(dir) : 0L;

            list.Add(new InstalledSdkInfo(
                Tag: tag,
                Version: version,
                SdkPath: Path.GetFullPath(dir),
                EditorDir: Path.GetFullPath(editorDir),
                EditorExePath: Path.GetFullPath(editorExe),
                HasSdk: hasSdk,
                HasEditor: hasEditor,
                HasEditorSource: hasEditorSource,
                SizeBytes: sizeBytes));
        }

        list.Sort(static (a, b) => BringProjectManifest.CompareVersionsDesc(a.Version, b.Version));
        return list;
    }

    public async Task<List<RemoteReleaseInfo>> FetchRemoteReleasesAsync(
        string? ownerRepo,
        CancellationToken ct = default)
    {
        string repo = string.IsNullOrWhiteSpace(ownerRepo) ? HubState.DefaultEngineRepo : ownerRepo.Trim();
        string[] parts = repo.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            throw new ArgumentException($"Invalid GitHub repository '{repo}'. Expected 'owner/repo'.", nameof(ownerRepo));
        }

        string url = $"https://api.github.com/repos/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}/releases?per_page=20";
        using HttpRequestMessage req = CreateGitHubRequest(url, acceptJson: true);
        using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string snippet = body.Length > 200 ? body[..200] : body;
            throw new HttpRequestException($"GitHub Releases API returned {(int)resp.StatusCode} ({resp.ReasonPhrase}). {snippet}");
        }

        await using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        string rid = _paths.CurrentRid;
        List<RemoteReleaseInfo> releases = [];

        foreach (JsonElement rel in doc.RootElement.EnumerateArray())
        {
            if (rel.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            string tag = rel.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            string name = rel.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? tag : tag;
            string htmlUrl = rel.TryGetProperty("html_url", out JsonElement htmlEl) ? htmlEl.GetString() ?? string.Empty : string.Empty;
            bool prerelease = rel.TryGetProperty("prerelease", out JsonElement preEl) && preEl.ValueKind == JsonValueKind.True;

            DateTimeOffset? publishedAt = null;
            if (rel.TryGetProperty("published_at", out JsonElement pubEl) &&
                pubEl.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(pubEl.GetString(), out DateTimeOffset dto))
            {
                publishedAt = dto;
            }

            string? sdkZipUrl = null;
            string? editorZipUrl = null;
            string expectedSdkName = $"bring-sdk-{tag}.zip";
            string expectedEditorName = $"bring-editor-{tag}-{rid}.zip";

            if (rel.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsEl.EnumerateArray())
                {
                    string assetName = asset.TryGetProperty("name", out JsonElement aName) ? aName.GetString() ?? string.Empty : string.Empty;
                    string downloadUrl = asset.TryGetProperty("browser_download_url", out JsonElement aUrl) ? aUrl.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(downloadUrl))
                    {
                        continue;
                    }

                    if (assetName.Equals(expectedSdkName, StringComparison.OrdinalIgnoreCase) ||
                        (sdkZipUrl == null &&
                         assetName.StartsWith("bring-sdk-", StringComparison.OrdinalIgnoreCase) &&
                         assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
                    {
                        sdkZipUrl = downloadUrl;
                    }
                    else if (assetName.Equals(expectedEditorName, StringComparison.OrdinalIgnoreCase) ||
                             (editorZipUrl == null &&
                              assetName.StartsWith("bring-editor-", StringComparison.OrdinalIgnoreCase) &&
                              assetName.EndsWith($"-{rid}.zip", StringComparison.OrdinalIgnoreCase)))
                    {
                        editorZipUrl = downloadUrl;
                    }
                }
            }

            releases.Add(new RemoteReleaseInfo(
                Tag: tag,
                Version: BringProjectManifest.NormalizeVersion(tag),
                Name: string.IsNullOrWhiteSpace(name) ? tag : name,
                PublishedAt: publishedAt,
                SdkZipUrl: sdkZipUrl,
                EditorZipUrl: editorZipUrl,
                HtmlUrl: htmlUrl,
                IsPrerelease: prerelease));
        }

        releases.Sort(static (a, b) => BringProjectManifest.CompareVersionsDesc(a.Version, b.Version));
        return releases;
    }

    public async Task InstallVersionAsync(
        RemoteReleaseInfo release,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        string tag = BringProjectManifest.FormatTag(release.Tag);
        if (string.IsNullOrWhiteSpace(tag))
        {
            throw new ArgumentException("Release tag cannot be empty.", nameof(release));
        }

        string sdkDir = _paths.GetSdkDir(tag);
        string editorDir = _paths.GetEditorDir(tag);
        string editorExe = _paths.GetEditorExePath(tag);
        string engineCsproj = Path.Combine(sdkDir, "src", "BringEngine", "BringEngine.csproj");

        string tempRoot = Path.Combine(Path.GetTempPath(), $"bring-hub-install-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            // Step 1: Install SDK if missing
            if (!File.Exists(engineCsproj))
            {
                if (string.IsNullOrWhiteSpace(release.SdkZipUrl))
                {
                    throw new InvalidOperationException($"Release {tag} does not include a bring-sdk-*.zip asset.");
                }

                string sdkZipPath = Path.Combine(tempRoot, $"bring-sdk-{tag}.zip");
                await DownloadFileAsync(
                    release.SdkZipUrl,
                    sdkZipPath,
                    stage: $"Downloading SDK {tag}",
                    progressStart: 0.0,
                    progressSpan: 0.45,
                    progress: progress,
                    ct: ct).ConfigureAwait(false);

                progress?.Report(new InstallProgress($"Extracting SDK {tag}", 0.48, "Unpacking SDK archive..."));
                string extractDir = Path.Combine(tempRoot, "sdk-extract");
                ExtractZipSafely(sdkZipPath, extractDir);

                string sourceDir = UnwrapSingleTopLevelDir(extractDir);
                if (!File.Exists(Path.Combine(sourceDir, "src", "BringEngine", "BringEngine.csproj")))
                {
                    throw new InvalidOperationException($"Downloaded SDK archive for {tag} is missing src/BringEngine/BringEngine.csproj.");
                }

                Directory.CreateDirectory(_paths.SdkRootDir);
                bool hadExistingEditor = Directory.Exists(editorDir);
                string? preservedEditorDir = null;
                if (hadExistingEditor)
                {
                    preservedEditorDir = Path.Combine(tempRoot, "preserved-editor");
                    MoveDirectoryRobust(editorDir, preservedEditorDir);
                }

                if (Directory.Exists(sdkDir))
                {
                    Directory.Delete(sdkDir, recursive: true);
                }

                MoveDirectoryRobust(sourceDir, sdkDir);

                if (preservedEditorDir != null && Directory.Exists(preservedEditorDir))
                {
                    MoveDirectoryRobust(preservedEditorDir, editorDir);
                }
            }

            // Step 2: Install Editor (prebuilt zip or fallback dotnet publish)
            if (!string.IsNullOrWhiteSpace(release.EditorZipUrl))
            {
                string editorZipPath = Path.Combine(tempRoot, $"bring-editor-{tag}-{_paths.CurrentRid}.zip");
                await DownloadFileAsync(
                    release.EditorZipUrl,
                    editorZipPath,
                    stage: $"Downloading BringEditor {tag}",
                    progressStart: 0.55,
                    progressSpan: 0.35,
                    progress: progress,
                    ct: ct).ConfigureAwait(false);

                progress?.Report(new InstallProgress($"Extracting BringEditor {tag}", 0.92, "Installing editor binary..."));
                string editorExtract = Path.Combine(tempRoot, "editor-extract");
                ExtractZipSafely(editorZipPath, editorExtract);

                string resolvedEditorSource = ResolveEditorPayloadRoot(editorExtract);
                if (Directory.Exists(editorDir))
                {
                    Directory.Delete(editorDir, recursive: true);
                }

                MoveDirectoryRobust(resolvedEditorSource, editorDir);
                EnsureUnixExecutable(editorExe);

                progress?.Report(new InstallProgress($"Installed {tag}", 1.0, $"SDK & BringEditor {tag} ready."));
            }
            else if (!File.Exists(editorExe))
            {
                string editorCsproj = Path.Combine(sdkDir, "tools", "BringEditor", "BringEditor.csproj");
                if (File.Exists(editorCsproj))
                {
                    await BuildEditorFromInstalledSdkAsync(tag, progress, ct).ConfigureAwait(false);
                }
                else
                {
                    progress?.Report(new InstallProgress(
                        $"Installed SDK {tag}",
                        1.0,
                        $"SDK {tag} installed (no BringEditor available in this release)."));
                }
            }
            else
            {
                progress?.Report(new InstallProgress($"Installed {tag}", 1.0, $"SDK & BringEditor {tag} ready."));
            }
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    public async Task BuildEditorFromInstalledSdkAsync(
        string tagOrVersion,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        string tag = BringProjectManifest.FormatTag(tagOrVersion);
        string sdkDir = _paths.GetSdkDir(tag);
        string editorCsproj = Path.Combine(sdkDir, "tools", "BringEditor", "BringEditor.csproj");
        if (!File.Exists(editorCsproj))
        {
            throw new FileNotFoundException($"BringEditor source project not found in SDK {tag}.", editorCsproj);
        }

        string editorDir = _paths.GetEditorDir(tag);
        string editorExe = _paths.GetEditorExePath(tag);
        string stagingDir = Path.Combine(sdkDir, $".editor-build-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            progress?.Report(new InstallProgress(
                $"Building BringEditor {tag}",
                -1,
                $"Running dotnet publish for {_paths.CurrentRid}..."));

            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = sdkDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            psi.ArgumentList.Add("publish");
            psi.ArgumentList.Add(editorCsproj);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("Release");
            psi.ArgumentList.Add("-r");
            psi.ArgumentList.Add(_paths.CurrentRid);
            psi.ArgumentList.Add("-p:BringEditorGui=true");
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(stagingDir);

            using Process proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start 'dotnet publish' process.");

            var logTail = new Queue<string>(32);
            object logLock = new();

            void CaptureLine(string? line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    return;
                }

                string trimmed = line.Trim();
                lock (logLock)
                {
                    if (logTail.Count >= 24)
                    {
                        logTail.Dequeue();
                    }

                    logTail.Enqueue(trimmed);
                }

                progress?.Report(new InstallProgress($"Building BringEditor {tag}", -1, trimmed));
            }

            Task stdoutTask = ReadLinesAsync(proc.StandardOutput, CaptureLine, ct);
            Task stderrTask = ReadLinesAsync(proc.StandardError, CaptureLine, ct);

            try
            {
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(proc);
                throw;
            }

            if (proc.ExitCode != 0)
            {
                string tailText;
                lock (logLock)
                {
                    tailText = string.Join(Environment.NewLine, logTail);
                }

                throw new InvalidOperationException(
                    $"Failed to build BringEditor for {tag} (dotnet publish exit code {proc.ExitCode}).{Environment.NewLine}{tailText}");
            }

            string builtExe = Path.Combine(stagingDir, BringPaths.GetExeName("BringEditor"));
            if (!File.Exists(builtExe))
            {
                throw new InvalidOperationException($"dotnet publish completed but '{builtExe}' was not produced.");
            }

            if (Directory.Exists(editorDir))
            {
                Directory.Delete(editorDir, recursive: true);
            }

            MoveDirectoryRobust(stagingDir, editorDir);
            EnsureUnixExecutable(editorExe);

            progress?.Report(new InstallProgress(
                $"Built BringEditor {tag}",
                1.0,
                $"BringEditor {tag} is ready."));
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    public bool UninstallVersion(string tagOrVersion)
    {
        string sdkDir = _paths.GetSdkDir(tagOrVersion);
        string fullRoot = BringPaths.NormalizeDirectoryPath(_paths.SdkRootDir);
        string fullTarget = BringPaths.NormalizeDirectoryPath(sdkDir);

        if (!fullTarget.StartsWith(fullRoot + Path.DirectorySeparatorChar, BringPaths.PathComparison))
        {
            throw new InvalidOperationException($"Refusing to delete path outside SDK root: {fullTarget}");
        }

        if (!Directory.Exists(fullTarget))
        {
            return false;
        }

        Directory.Delete(fullTarget, recursive: true);
        return true;
    }

    public static string FormatByteSize(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024.0 && unit < units.Length - 1)
        {
            value /= 1024.0;
            unit++;
        }

        return unit == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes} B")
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.0} {units[unit]}");
    }

    private async Task DownloadFileAsync(
        string url,
        string destinationPath,
        string stage,
        double progressStart,
        double progressSpan,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        progress?.Report(new InstallProgress(stage, progressStart, "Connecting..."));

        using HttpRequestMessage req = CreateGitHubRequest(url, acceptJson: false);
        using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        long? totalBytes = resp.Content.Headers.ContentLength;
        await using Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using FileStream dst = File.Create(destinationPath);

        byte[] buffer = new byte[81920];
        long downloaded = 0;
        int read;
        long lastReportTicks = 0;

        while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            downloaded += read;

            long now = Environment.TickCount64;
            if (now - lastReportTicks >= 80 || (totalBytes.HasValue && downloaded >= totalBytes.Value))
            {
                lastReportTicks = now;
                if (totalBytes.HasValue && totalBytes.Value > 0)
                {
                    double pct = Math.Clamp((double)downloaded / totalBytes.Value, 0.0, 1.0);
                    string detail = $"{FormatByteSize(downloaded)} / {FormatByteSize(totalBytes.Value)}";
                    progress?.Report(new InstallProgress(stage, progressStart + (pct * progressSpan), detail));
                }
                else
                {
                    progress?.Report(new InstallProgress(stage, -1, $"{FormatByteSize(downloaded)} downloaded"));
                }
            }
        }
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(15),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"BringHub/{HubVersion.Version}");
        return client;
    }

    private static HttpRequestMessage CreateGitHubRequest(string url, bool acceptJson)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd($"BringHub/{HubVersion.Version}");
        if (acceptJson)
        {
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        }

        string? token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (string.IsNullOrWhiteSpace(token))
        {
            token = Environment.GetEnvironmentVariable("GH_TOKEN");
        }

        // Only send GitHub auth token to github.com / api.github.com hosts
        if (!string.IsNullOrWhiteSpace(token) &&
            Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
            (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        }

        return req;
    }

    private static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        string fullDest = BringPaths.NormalizeDirectoryPath(destinationDir) + Path.DirectorySeparatorChar;

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName))
            {
                continue;
            }

            string targetPath = Path.GetFullPath(Path.Combine(destinationDir, entry.FullName));
            if (!targetPath.StartsWith(fullDest, BringPaths.PathComparison))
            {
                throw new InvalidDataException($"Zip entry '{entry.FullName}' escapes target directory.");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    private static string UnwrapSingleTopLevelDir(string extractDir)
    {
        string[] files = Directory.GetFiles(extractDir);
        string[] dirs = Directory.GetDirectories(extractDir);
        if (files.Length == 0 && dirs.Length == 1)
        {
            return dirs[0];
        }

        return extractDir;
    }

    private static string ResolveEditorPayloadRoot(string extractDir)
    {
        string exeName = BringPaths.GetExeName("BringEditor");
        if (File.Exists(Path.Combine(extractDir, exeName)))
        {
            return extractDir;
        }

        string unwrapped = UnwrapSingleTopLevelDir(extractDir);
        if (File.Exists(Path.Combine(unwrapped, exeName)))
        {
            return unwrapped;
        }

        return unwrapped;
    }

    private static void MoveDirectoryRobust(string sourceDir, string destDir)
    {
        string? parent = Path.GetDirectoryName(destDir);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        try
        {
            Directory.Move(sourceDir, destDir);
        }
        catch (IOException)
        {
            // Cross-volume move fallback (e.g. %TEMP% on C: -> ~/.bring on another drive)
            CopyDirectoryRecursive(sourceDir, destDir);
            TryDeleteDirectory(sourceDir);
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string destSub = Path.Combine(destDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub);
        }
    }

    private static void EnsureUnixExecutable(string filePath)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(filePath))
        {
            return;
        }

        try
        {
            UnixFileMode current = File.GetUnixFileMode(filePath);
            File.SetUnixFileMode(
                filePath,
                current | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        catch
        {
            // Best-effort permission update
        }
    }

    private static long ComputeDirectorySizeSafe(string dir)
    {
        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch
                {
                    // Ignore transient files
                }
            }
        }
        catch
        {
            // Ignore unreadable directories
        }

        return total;
    }

    private static async Task ReadLinesAsync(StreamReader reader, Action<string?> onLine, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line == null)
            {
                break;
            }

            onLine(line);
        }
    }

    private static void TryKillProcess(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort cancellation cleanup
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }
}
