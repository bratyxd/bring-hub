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
    long SizeBytes,
    string PackerExePath = "",
    bool HasPacker = false);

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
            if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith('.'))
            {
                continue;
            }

            string engineCsproj = Path.Combine(dir, "src", "BringEngine", "BringEngine.csproj");
            string editorDir = Path.Combine(dir, "editor");
            string editorExe = Path.Combine(editorDir, BringPaths.GetExeName("BringEditor"));
            string packerExe = Path.Combine(editorDir, BringPaths.GetExeName("BringPacker"));
            string editorCsproj = Path.Combine(dir, "tools", "BringEditor", "BringEditor.csproj");

            bool hasSdk = File.Exists(engineCsproj);
            bool hasEditor = File.Exists(editorExe);
            bool hasPacker = File.Exists(packerExe);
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
                SizeBytes: sizeBytes,
                PackerExePath: Path.GetFullPath(packerExe),
                HasPacker: hasPacker));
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
        string packerExe = _paths.GetPackerExePath(tag);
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
                ReplaceDirectoryAtomically(sourceDir, sdkDir, preserveChildName: "editor");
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

                progress?.Report(new InstallProgress($"Extracting BringEditor {tag}", 0.92, "Installing editor & packer binaries..."));
                string editorExtract = Path.Combine(tempRoot, "editor-extract");
                ExtractZipSafely(editorZipPath, editorExtract);

                string resolvedEditorSource = ResolveEditorPayloadRoot(editorExtract);
                string expectedExeName = BringPaths.GetExeName("BringEditor");
                if (!File.Exists(Path.Combine(resolvedEditorSource, expectedExeName)))
                {
                    throw new InvalidOperationException(
                        $"Downloaded BringEditor archive for {tag} is missing {expectedExeName}.");
                }

                ReplaceDirectoryAtomically(resolvedEditorSource, editorDir);

                EnsureUnixExecutable(editorExe);
                EnsureUnixExecutable(packerExe);

                progress?.Report(new InstallProgress($"Installed {tag}", 1.0, $"SDK & BringEditor {tag} ready."));
            }
            else
            {
                string editorCsproj = Path.Combine(sdkDir, "tools", "BringEditor", "BringEditor.csproj");
                string packerCsproj = Path.Combine(sdkDir, "tools", "BringPacker", "BringPacker.csproj");
                bool missingEditor = !File.Exists(editorExe);
                bool missingPacker = File.Exists(packerCsproj) && !File.Exists(packerExe);

                if ((missingEditor || missingPacker) && File.Exists(editorCsproj))
                {
                    await BuildEditorFromInstalledSdkAsync(tag, progress, ct).ConfigureAwait(false);
                }
                else if (missingEditor)
                {
                    progress?.Report(new InstallProgress(
                        $"Installed SDK {tag}",
                        1.0,
                        $"SDK {tag} installed (no BringEditor available in this release)."));
                }
                else
                {
                    progress?.Report(new InstallProgress($"Installed {tag}", 1.0, $"SDK & BringEditor {tag} ready."));
                }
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
        string packerExe = _paths.GetPackerExePath(tag);
        string stagingDir = Path.Combine(sdkDir, $".editor-build-{Guid.NewGuid():N}");
        string packerStagingDir = Path.Combine(sdkDir, $".packer-build-{Guid.NewGuid():N}");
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
            psi.ArgumentList.Add("-p:DebugType=None");
            psi.ArgumentList.Add("-p:DebugSymbols=false");
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(stagingDir);

            using Process proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start 'dotnet publish' process.");

            var logTail = new Queue<string>(32);
            object logLock = new();

            void CaptureLine(string stageTitle, string? line)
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

                progress?.Report(new InstallProgress(stageTitle, -1, trimmed));
            }

            string editorStageTitle = $"Building BringEditor {tag}";
            Task stdoutTask = ReadLinesAsync(proc.StandardOutput, line => CaptureLine(editorStageTitle, line), ct);
            Task stderrTask = ReadLinesAsync(proc.StandardError, line => CaptureLine(editorStageTitle, line), ct);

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

            // Also build matching sibling BringPacker executable when present in the SDK
            string packerCsproj = Path.Combine(sdkDir, "tools", "BringPacker", "BringPacker.csproj");
            if (File.Exists(packerCsproj))
            {
                Directory.CreateDirectory(packerStagingDir);
                string packerStageTitle = $"Building BringPacker {tag}";
                progress?.Report(new InstallProgress(
                    packerStageTitle,
                    -1,
                    $"Publishing sibling BringPacker for {_paths.CurrentRid}..."));

                var packerPsi = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    WorkingDirectory = sdkDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };

                packerPsi.ArgumentList.Add("publish");
                packerPsi.ArgumentList.Add(packerCsproj);
                packerPsi.ArgumentList.Add("-c");
                packerPsi.ArgumentList.Add("Release");
                packerPsi.ArgumentList.Add("-r");
                packerPsi.ArgumentList.Add(_paths.CurrentRid);
                packerPsi.ArgumentList.Add("-p:SelfContained=true");
                packerPsi.ArgumentList.Add("-p:PublishSingleFile=true");
                packerPsi.ArgumentList.Add("-p:PublishReadyToRun=true");
                packerPsi.ArgumentList.Add("-p:DebugType=None");
                packerPsi.ArgumentList.Add("-p:DebugSymbols=false");
                packerPsi.ArgumentList.Add("-o");
                packerPsi.ArgumentList.Add(packerStagingDir);

                using Process? packerProc = Process.Start(packerPsi);
                if (packerProc != null)
                {
                    Task pOut = ReadLinesAsync(packerProc.StandardOutput, line => CaptureLine(packerStageTitle, line), ct);
                    Task pErr = ReadLinesAsync(packerProc.StandardError, line => CaptureLine(packerStageTitle, line), ct);
                    try
                    {
                        await packerProc.WaitForExitAsync(ct).ConfigureAwait(false);
                        await Task.WhenAll(pOut, pErr).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        TryKillProcess(packerProc);
                        throw;
                    }

                    if (packerProc.ExitCode == 0)
                    {
                        string packerExeName = BringPaths.GetExeName("BringPacker");
                        string builtPacker = Path.Combine(packerStagingDir, packerExeName);
                        string loosePackerDll = Path.Combine(packerStagingDir, "BringPacker.dll");
                        if (File.Exists(builtPacker) && !File.Exists(loosePackerDll))
                        {
                            File.Copy(builtPacker, Path.Combine(stagingDir, packerExeName), overwrite: true);
                        }
                    }
                }
            }

            ReplaceDirectoryAtomically(stagingDir, editorDir);
            EnsureUnixExecutable(editorExe);
            EnsureUnixExecutable(packerExe);

            progress?.Report(new InstallProgress(
                $"Built BringEditor {tag}",
                1.0,
                $"BringEditor {tag} is ready."));
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
            TryDeleteDirectory(packerStagingDir);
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
        string fullDestNoSlash = BringPaths.NormalizeDirectoryPath(destinationDir);
        string fullDest = fullDestNoSlash + Path.DirectorySeparatorChar;

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName))
            {
                continue;
            }

            string normalizedRel = entry.FullName.Replace('\\', '/');
            bool hasDrivePrefix = normalizedRel.Length >= 2 &&
                                  char.IsAsciiLetter(normalizedRel[0]) &&
                                  normalizedRel[1] == ':';
            if (Path.IsPathRooted(normalizedRel) || normalizedRel.StartsWith('/') || hasDrivePrefix)
            {
                throw new InvalidDataException($"Zip entry '{entry.FullName}' uses an absolute path.");
            }

            bool isDirectory = normalizedRel.EndsWith('/');
            string targetPath = Path.GetFullPath(Path.Combine(destinationDir, normalizedRel));

            if (isDirectory)
            {
                if (!targetPath.Equals(fullDestNoSlash, BringPaths.PathComparison) &&
                    !targetPath.StartsWith(fullDest, BringPaths.PathComparison))
                {
                    throw new InvalidDataException($"Zip entry '{entry.FullName}' escapes target directory.");
                }

                Directory.CreateDirectory(targetPath);
                continue;
            }

            if (!targetPath.StartsWith(fullDest, BringPaths.PathComparison))
            {
                throw new InvalidDataException($"Zip entry '{entry.FullName}' escapes target directory.");
            }

            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(targetPath, overwrite: true);
            RestoreZipUnixPermissions(entry, targetPath);
        }
    }

    internal static bool TryComputeSafeUnixExecutableMode(int externalAttributes, out UnixFileMode mode)
    {
        int unixMode = (externalAttributes >> 16) & 0xFFFF;
        int fileType = unixMode & 0xF000;
        const UnixFileMode ExecuteMask =
            UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        const UnixFileMode AllowedMask =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        // Mask to 0777 (0x01FF) first to drop setuid/setgid/sticky (0x0E00), then require an execute bit
        // and clamp to 0755 (0x01ED) so group/other write bits are also stripped.
        UnixFileMode rawPerm = (UnixFileMode)(unixMode & 0x01FF);
        if ((fileType == 0x8000 || fileType == 0) && (rawPerm & ExecuteMask) != UnixFileMode.None)
        {
            mode = (rawPerm & AllowedMask) | UnixFileMode.UserRead | UnixFileMode.UserWrite;
            return true;
        }

        mode = UnixFileMode.None;
        return false;
    }

    private static void RestoreZipUnixPermissions(ZipArchiveEntry entry, string targetPath)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        if (TryComputeSafeUnixExecutableMode(entry.ExternalAttributes, out UnixFileMode mode))
        {
            try
            {
                File.SetUnixFileMode(targetPath, mode);
            }
            catch
            {
                // Best-effort Unix mode restoration
            }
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

    internal static void ReplaceDirectoryAtomically(
        string sourceDir,
        string targetDir,
        string? preserveChildName = null,
        Action<string, string>? moveDirectory = null)
    {
        Action<string, string> mover = moveDirectory ?? Directory.Move;
        string fullSource = BringPaths.NormalizeDirectoryPath(sourceDir);
        string fullTarget = BringPaths.NormalizeDirectoryPath(targetDir);
        string parentDir = Path.GetDirectoryName(fullTarget)
            ?? throw new InvalidOperationException($"Cannot determine parent directory for '{fullTarget}'.");
        Directory.CreateDirectory(parentDir);

        string targetName = Path.GetFileName(fullTarget);
        string? sourceParent = Path.GetDirectoryName(fullSource);
        bool sourceAlreadyInParent = !string.IsNullOrEmpty(sourceParent) &&
                                     BringPaths.NormalizeDirectoryPath(sourceParent)
                                         .Equals(BringPaths.NormalizeDirectoryPath(parentDir), BringPaths.PathComparison);

        string stagedDir = sourceAlreadyInParent
            ? fullSource
            : Path.Combine(parentDir, $".{targetName}-stage-{Guid.NewGuid():N}");
        bool ownsStagedDir = !sourceAlreadyInParent;

        if (ownsStagedDir)
        {
            StageDirectoryIntoParent(fullSource, stagedDir, mover);
        }

        string backupDir = Path.Combine(parentDir, $".{targetName}-backup-{Guid.NewGuid():N}");
        bool movedExistingToBackup = false;
        bool movedStagedToTarget = false;
        bool movedPreservedChild = false;
        string? targetPreservedChild = string.IsNullOrEmpty(preserveChildName) ? null : Path.Combine(fullTarget, preserveChildName);
        string? backupPreservedChild = string.IsNullOrEmpty(preserveChildName) ? null : Path.Combine(backupDir, preserveChildName);

        try
        {
            if (Directory.Exists(fullTarget))
            {
                mover(fullTarget, backupDir);
                movedExistingToBackup = true;
            }

            mover(stagedDir, fullTarget);
            movedStagedToTarget = true;

            if (movedExistingToBackup &&
                backupPreservedChild != null &&
                targetPreservedChild != null &&
                Directory.Exists(backupPreservedChild))
            {
                if (Directory.Exists(targetPreservedChild))
                {
                    Directory.Delete(targetPreservedChild, recursive: true);
                }

                mover(backupPreservedChild, targetPreservedChild);
                movedPreservedChild = true;
            }
        }
        catch
        {
            if (movedPreservedChild &&
                targetPreservedChild != null &&
                backupPreservedChild != null &&
                Directory.Exists(targetPreservedChild) &&
                Directory.Exists(backupDir))
            {
                try
                {
                    if (Directory.Exists(backupPreservedChild))
                    {
                        Directory.Delete(backupPreservedChild, recursive: true);
                    }

                    Directory.Move(targetPreservedChild, backupPreservedChild);
                }
                catch
                {
                    // Best-effort rollback of preserved child
                }
            }

            if (movedStagedToTarget && Directory.Exists(fullTarget))
            {
                try
                {
                    Directory.Delete(fullTarget, recursive: true);
                }
                catch
                {
                    // Best-effort cleanup of partial target before restoring backup
                }
            }

            if (movedExistingToBackup && Directory.Exists(backupDir))
            {
                try
                {
                    if (Directory.Exists(fullTarget))
                    {
                        Directory.Delete(fullTarget, recursive: true);
                    }

                    Directory.Move(backupDir, fullTarget);
                }
                catch
                {
                    // Best-effort rollback; preserve original exception
                }
            }

            if (ownsStagedDir && Directory.Exists(stagedDir))
            {
                TryDeleteDirectory(stagedDir);
            }

            throw;
        }

        if (movedExistingToBackup)
        {
            TryDeleteDirectory(backupDir);
        }
    }

    private static void StageDirectoryIntoParent(string fullSource, string stagedDir, Action<string, string> mover)
    {
        try
        {
            mover(fullSource, stagedDir);
            return;
        }
        catch (IOException ex) when (IsCrossDeviceMoveException(ex, fullSource, stagedDir))
        {
            // Cross-volume staging (e.g. %TEMP% on C: -> ~/.bring/sdk on another drive, or /tmp tmpfs -> /home):
            // copy into same-volume stagedDir, then remove fullSource without swallowing delete errors.
        }

        try
        {
            CopyDirectoryRecursive(fullSource, stagedDir);
            Directory.Delete(fullSource, recursive: true);
        }
        catch
        {
            TryDeleteDirectory(stagedDir);
            throw;
        }
    }

    private static bool IsCrossDeviceMoveException(IOException ex, string sourceDir, string destDir)
    {
        if (OperatingSystem.IsWindows())
        {
            const int ErrorNotSameDeviceHResult = unchecked((int)0x80070011);
            if (ex.HResult == ErrorNotSameDeviceHResult || (ex.HResult & 0xFFFF) == 17)
            {
                return true;
            }

            string? sourceRoot = Path.GetPathRoot(sourceDir);
            string? destRoot = Path.GetPathRoot(destDir);
            return !string.IsNullOrEmpty(sourceRoot) &&
                   !string.IsNullOrEmpty(destRoot) &&
                   !sourceRoot.Equals(destRoot, StringComparison.OrdinalIgnoreCase);
        }

        // POSIX EXDEV is errno 18 on both Linux and macOS.
        return ex.HResult == 18 ||
               ex.Message.Contains("cross-device", StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(destFile, File.GetUnixFileMode(file));
                }
                catch
                {
                    // Best-effort Unix mode preservation on cross-volume copy
                }
            }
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
