using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BringHub.Core;

public sealed partial class BringProjectManifest
{
    public const int CurrentSchemaVersion = 1;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly string[] IgnoredExeNames =
    [
        "BringEditor",
        "BringPacker",
        "BringRig2D",
        "BringHub",
        "createdump",
    ];

    private static readonly string[] IgnoredCsprojFileNames =
    [
        "BringEngine.csproj",
        "BringEngine.Tests.csproj",
        "SimTests.csproj",
        "BringEditor.csproj",
        "BringPacker.csproj",
        "BringRig2D.csproj",
    ];

    private static readonly HashSet<string> NonExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".so", ".dylib", ".pdb", ".json", ".bpack", ".bproj", ".csproj", ".txt", ".md",
        ".hlsl", ".zip", ".png", ".jpg", ".jpeg", ".wav", ".ogg", ".ttf", ".glb",
        ".gltf", ".xml", ".props", ".targets", ".deps", ".runtimeconfig", ".config",
        ".a", ".lib", ".exp", ".sym", ".dsym", ".log",
    };

    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("engine_version")]
    public string EngineVersion { get; set; } = string.Empty;

    [JsonPropertyName("project_file")]
    public string ProjectFile { get; set; } = string.Empty;

    [JsonPropertyName("game_exe")]
    public string GameExe { get; set; } = string.Empty;

    /// <summary>
    /// Deprecated v1 manifest key tolerated only during deserialization for backwards compatibility.
    /// Always discarded on read and omitted on write; Bring Engine always uses canonical <c>assets/</c>.
    /// </summary>
    [JsonInclude]
    [JsonPropertyName("assets_dir")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    private string? LegacyAssetsDir
    {
        get => null;
        set { }
    }

    /// <summary>
    /// Deprecated v1 manifest key tolerated only during deserialization for backwards compatibility.
    /// Always discarded on read and omitted on write; Bring Engine always uses canonical <c>raw_assets/</c>.
    /// </summary>
    [JsonInclude]
    [JsonPropertyName("raw_assets_dir")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    private string? LegacyRawAssetsDir
    {
        get => null;
        set { }
    }

    private string _defaultWorkspace = "level";
    private bool _hasExplicitDefaultWorkspace;

    [JsonPropertyName("startup_scene")]
    public string StartupScene { get; set; } = string.Empty;

    [JsonPropertyName("default_workspace")]
    public string DefaultWorkspace
    {
        get => _defaultWorkspace;
        set
        {
            _defaultWorkspace = value;
            _hasExplicitDefaultWorkspace = true;
        }
    }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public static string NormalizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string trimmed = raw.Trim();
        if (trimmed.Length > 0 && (trimmed[0] == 'v' || trimmed[0] == 'V'))
        {
            trimmed = trimmed[1..].TrimStart();
        }

        return trimmed;
    }

    public static bool IsValidEngineVersion(string? normalized)
    {
        if (string.IsNullOrEmpty(normalized) || normalized[0] == '.')
        {
            return false;
        }

        bool prevDot = false;
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            bool allowed = (c >= '0' && c <= '9') ||
                           (c >= 'A' && c <= 'Z') ||
                           (c >= 'a' && c <= 'z') ||
                           c == '.' ||
                           c == '_' ||
                           c == '+' ||
                           c == '-';
            if (!allowed)
            {
                return false;
            }

            if (c == '.')
            {
                if (prevDot)
                {
                    return false;
                }

                prevDot = true;
            }
            else
            {
                prevDot = false;
            }
        }

        return true;
    }

    public static string FormatTag(string? raw)
    {
        string normalized = NormalizeVersion(raw);
        return IsValidEngineVersion(normalized) ? $"v{normalized}" : string.Empty;
    }

    public static bool TryParseSemVer(string? raw, out Version version, out string? preRelease)
    {
        version = new Version(0, 0, 0);
        preRelease = null;

        string normalized = NormalizeVersion(raw);
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        int plusIdx = normalized.IndexOf('+', StringComparison.Ordinal);
        if (plusIdx >= 0)
        {
            normalized = normalized[..plusIdx];
        }

        int dashIdx = normalized.IndexOf('-', StringComparison.Ordinal);
        string core = dashIdx >= 0 ? normalized[..dashIdx] : normalized;
        if (dashIdx >= 0)
        {
            preRelease = normalized[(dashIdx + 1)..];
        }

        string[] parts = core.Split('.');
        if (parts.Length < 2 || parts.Length > 4)
        {
            return false;
        }

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major) || major < 0 ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor) || minor < 0)
        {
            return false;
        }

        int patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch) || patch < 0))
        {
            return false;
        }

        version = new Version(major, minor, patch);
        return true;
    }

    public static int CompareVersionsDesc(string? left, string? right)
    {
        bool leftParsed = TryParseSemVer(left, out Version leftVer, out string? leftPre);
        bool rightParsed = TryParseSemVer(right, out Version rightVer, out string? rightPre);

        if (leftParsed && rightParsed)
        {
            int cmp = rightVer.CompareTo(leftVer);
            if (cmp != 0)
            {
                return cmp;
            }

            // Release version ranks higher than pre-release of the same major.minor.patch
            bool leftHasPre = !string.IsNullOrEmpty(leftPre);
            bool rightHasPre = !string.IsNullOrEmpty(rightPre);
            if (leftHasPre != rightHasPre)
            {
                return leftHasPre ? 1 : -1;
            }

            return string.Compare(rightPre, leftPre, StringComparison.OrdinalIgnoreCase);
        }

        if (leftParsed != rightParsed)
        {
            return leftParsed ? -1 : 1;
        }

        return string.Compare(right, left, StringComparison.OrdinalIgnoreCase);
    }

    public static bool SupportsBprojPositionalArg(string? tagOrVersion)
    {
        if (!TryParseSemVer(tagOrVersion, out Version ver, out _))
        {
            // Custom or non-semver tag: assume modern BringEditor
            return true;
        }

        return ver >= new Version(0, 18, 0);
    }

    public static bool TryLoadFromFile(string bprojPath, out BringProjectManifest? manifest, out string error)
    {
        manifest = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(bprojPath))
        {
            error = "Project file path is empty.";
            return false;
        }

        if (!File.Exists(bprojPath))
        {
            error = $"Project file not found: {bprojPath}";
            return false;
        }

        try
        {
            byte[] rawBytes = File.ReadAllBytes(bprojPath);
            ReadOnlySpan<byte> utf8 = StripUtf8Bom(rawBytes);

            if (utf8.IsEmpty)
            {
                error = $"Project file is empty: {bprojPath}";
                return false;
            }

            BringProjectManifest? parsed = JsonSerializer.Deserialize<BringProjectManifest>(utf8, ReadOptions);
            if (parsed == null)
            {
                error = $"Project file deserialized to null: {bprojPath}";
                return false;
            }

            if (parsed.SchemaVersion <= 0)
            {
                error = $"Unsupported schema_version ({parsed.SchemaVersion}) in {bprojPath}.";
                return false;
            }

            string rawVersion = parsed.EngineVersion ?? string.Empty;
            parsed.EngineVersion = NormalizeVersion(rawVersion);
            if (!string.IsNullOrEmpty(parsed.EngineVersion) && !IsValidEngineVersion(parsed.EngineVersion))
            {
                error = $"Invalid 'engine_version' '{rawVersion}' in '{bprojPath}' (allowed characters: [0-9A-Za-z._+-], no leading '.' or '..').";
                return false;
            }

            if (string.IsNullOrWhiteSpace(parsed.Name))
            {
                error = $"Project manifest (.bproj) '{bprojPath}' is missing a non-empty 'name'.";
                return false;
            }

            parsed.Name = parsed.Name.Trim();

            parsed.ProjectFile = parsed.ProjectFile?.Trim() ?? string.Empty;
            parsed.GameExe = parsed.GameExe?.Trim() ?? string.Empty;
            parsed.StartupScene = parsed.StartupScene?.Trim() ?? string.Empty;

            if (parsed._hasExplicitDefaultWorkspace)
            {
                if (!TryNormalizeExplicitWorkspace(parsed.DefaultWorkspace, out string normalizedWorkspace))
                {
                    error = $"Invalid 'default_workspace' '{parsed.DefaultWorkspace}' in '{bprojPath}' (expected 'level', 'vfx', or 'ui').";
                    return false;
                }

                parsed.DefaultWorkspace = normalizedWorkspace;
            }
            else
            {
                parsed.DefaultWorkspace = "level";
            }

            StripDeprecatedExtensionKeys(parsed.ExtensionData);

            manifest = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON in '{bprojPath}': {ex.Message}";
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            error = $"Access denied reading '{bprojPath}': {ex.Message}";
            return false;
        }
        catch (IOException ex)
        {
            error = $"Failed to read '{bprojPath}': {ex.Message}";
            return false;
        }
    }

    public static void SaveAtomic(string bprojPath, BringProjectManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(bprojPath))
        {
            throw new ArgumentException("Project file path cannot be empty.", nameof(bprojPath));
        }

        string fullPath = Path.GetFullPath(bprojPath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (manifest.SchemaVersion <= 0)
        {
            manifest.SchemaVersion = CurrentSchemaVersion;
        }

        string rawVersion = manifest.EngineVersion ?? string.Empty;
        string normalizedVersion = NormalizeVersion(rawVersion);
        if (!string.IsNullOrEmpty(normalizedVersion) && !IsValidEngineVersion(normalizedVersion))
        {
            throw new ArgumentException(
                $"Invalid engine_version '{rawVersion}' (allowed characters: [0-9A-Za-z._+-], no leading '.' or '..').",
                nameof(manifest));
        }

        string trimmedName = manifest.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedName))
        {
            throw new ArgumentException("Project manifest 'name' must not be empty.", nameof(manifest));
        }

        manifest.EngineVersion = normalizedVersion;
        manifest.Name = trimmedName;
        manifest.ProjectFile = manifest.ProjectFile?.Trim() ?? string.Empty;
        manifest.GameExe = manifest.GameExe?.Trim() ?? string.Empty;
        manifest.StartupScene = manifest.StartupScene?.Trim() ?? string.Empty;
        manifest.DefaultWorkspace = TryNormalizeExplicitWorkspace(manifest.DefaultWorkspace, out string normalizedWorkspace)
            ? normalizedWorkspace
            : "level";

        StripDeprecatedExtensionKeys(manifest.ExtensionData);

        string json = JsonSerializer.Serialize(manifest, WriteOptions) + "\n";
        WriteAllTextAtomic(fullPath, json);
    }

    public static string? FindInDirectory(string projectDir)
    {
        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
        {
            return null;
        }

        string[] matches = Directory.GetFiles(projectDir, "*.bproj", SearchOption.TopDirectoryOnly);
        if (matches.Length == 0)
        {
            return null;
        }

        SortPathsDeterministically(matches);
        return Path.GetFullPath(matches[0]);
    }

    public static bool DetectLegacyProject(string projectDir, out BringProjectManifest? manifest)
    {
        manifest = null;
        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
        {
            return false;
        }

        string fullDir = BringPaths.NormalizeDirectoryPath(projectDir);
        string sdkPropsPath = Path.Combine(fullDir, ".bring-sdk.props");
        string gameJsonPath = Path.Combine(fullDir, "game.json");
        string srcDir = Path.Combine(fullDir, "src");

        bool hasSdkProps = File.Exists(sdkPropsPath);
        bool hasGameJson = File.Exists(gameJsonPath);

        string? primaryCsproj = FindPrimaryCsproj(fullDir, srcDir, out bool referencesBringEngine, out string? assemblyName);

        if (!hasSdkProps && !referencesBringEngine && !(hasGameJson && primaryCsproj != null))
        {
            return false;
        }

        string engineVersion = hasSdkProps ? ExtractVersionFromSdkProps(sdkPropsPath) : string.Empty;
        string? gameTitle = hasGameJson ? ExtractTitleFromGameJson(gameJsonPath) : null;

        string name = !string.IsNullOrWhiteSpace(gameTitle)
            ? gameTitle
            : !string.IsNullOrWhiteSpace(assemblyName)
                ? assemblyName
                : Path.GetFileName(fullDir);

        string relProjectFile = primaryCsproj != null
            ? ToRelativeForwardSlash(fullDir, primaryCsproj)
            : string.Empty;

        string startupScene = FindFirstLevelScene(fullDir);

        var detected = new BringProjectManifest
        {
            SchemaVersion = CurrentSchemaVersion,
            Name = name,
            EngineVersion = engineVersion,
            ProjectFile = relProjectFile,
            GameExe = string.Empty,
            StartupScene = startupScene,
            DefaultWorkspace = "level",
        };

        string? detectedExe = DetectGameExe(fullDir, detected);
        if (!string.IsNullOrWhiteSpace(detectedExe))
        {
            detected.GameExe = ToRelativeForwardSlash(fullDir, detectedExe);
        }

        manifest = detected;
        return true;
    }

    public static void WriteSdkPropsAtomic(string projectDir, string sdkDir)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            throw new ArgumentException("Project directory cannot be empty.", nameof(projectDir));
        }

        if (string.IsNullOrWhiteSpace(sdkDir))
        {
            throw new ArgumentException("SDK directory cannot be empty.", nameof(sdkDir));
        }

        Directory.CreateDirectory(projectDir);
        string propsPath = Path.Combine(projectDir, ".bring-sdk.props");
        string normalizedSdkDir = BringPaths.NormalizeDirectoryPath(sdkDir);

        var doc = new XDocument(
            new XElement("Project",
                new XElement("PropertyGroup",
                    new XElement("BringEngineDir", normalizedSdkDir))));

        string xml = doc.ToString(SaveOptions.None) + "\n";
        WriteAllTextAtomic(propsPath, xml);
    }

    public static bool TryResolveProjectPath(string projectRoot, string? relativeOrAbsolute, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relativeOrAbsolute) || relativeOrAbsolute.IndexOf('\0') >= 0)
        {
            return false;
        }

        try
        {
            string raw = relativeOrAbsolute.Trim();
            if (!OperatingSystem.IsWindows() && raw.IndexOf('\\') >= 0)
            {
                raw = raw.Replace('\\', '/');
            }

            if (Path.IsPathRooted(raw))
            {
                fullPath = Path.GetFullPath(raw);
                return true;
            }

            if (string.IsNullOrWhiteSpace(projectRoot) || projectRoot.IndexOf('\0') >= 0)
            {
                return false;
            }

            fullPath = Path.GetFullPath(Path.Combine(projectRoot, raw));
            return true;
        }
        catch
        {
            fullPath = string.Empty;
            return false;
        }
    }

    public static bool IsPlatformRunnableFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        string fileName = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        string ext = Path.GetExtension(fileName);
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(ext) && NonExecutableExtensions.Contains(ext))
        {
            return false;
        }

        if (fileName.Contains(".so.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return IsUnixExecutable(filePath);
    }

    public static bool TryDetectGameCsproj(string projectDir, BringProjectManifest? manifest, out string csprojPath)
    {
        csprojPath = string.Empty;
        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
        {
            return false;
        }

        string fullDir = BringPaths.NormalizeDirectoryPath(projectDir);

        if (manifest != null &&
            !string.IsNullOrWhiteSpace(manifest.ProjectFile) &&
            TryResolveProjectPath(fullDir, manifest.ProjectFile, out string explicitProj) &&
            explicitProj.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(explicitProj))
        {
            csprojPath = explicitProj;
            return true;
        }

        string srcDir = Path.Combine(fullDir, "src");
        if (Directory.Exists(srcDir))
        {
            if (TryFindGameCsprojInDirectory(srcDir, out csprojPath))
            {
                return true;
            }

            try
            {
                string[] subDirs = Directory.GetDirectories(srcDir);
                SortPathsDeterministically(subDirs);
                foreach (string subDir in subDirs)
                {
                    string subName = Path.GetFileName(subDir);
                    if (subName.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                        subName.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                        subName.Equals(".git", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (TryFindGameCsprojInDirectory(subDir, out csprojPath))
                    {
                        return true;
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient IO issues
            }
            catch (UnauthorizedAccessException)
            {
                // Ignore unreadable subdirectories
            }
        }

        return TryFindGameCsprojInDirectory(fullDir, out csprojPath);
    }

    public static string? DetectGameExe(string projectDir, BringProjectManifest? manifest)
    {
        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
        {
            return null;
        }

        string fullDir = BringPaths.NormalizeDirectoryPath(projectDir);

        // 1. Explicit game_exe configured in the manifest (must exist and be runnable on current OS)
        if (manifest != null &&
            !string.IsNullOrWhiteSpace(manifest.GameExe) &&
            TryResolveProjectPath(fullDir, manifest.GameExe, out string explicitExe) &&
            IsPlatformRunnableFile(explicitExe))
        {
            return explicitExe;
        }

        List<string> expectedStems = BuildExpectedExecutableStems(manifest);

        // 2. Scan dist/ (root, current-OS RID subdirs first, then any other depth-1 subdirs)
        string distDir = Path.Combine(fullDir, "dist");
        if (Directory.Exists(distDir))
        {
            List<string> distDirs = [distDir];
            AddCurrentOsRidSubdirs(distDirs, distDir, tailSubdir: null);
            try
            {
                string[] extraSubDirs = Directory.GetDirectories(distDir);
                SortPathsDeterministically(extraSubDirs);
                foreach (string subDir in extraSubDirs)
                {
                    string subName = Path.GetFileName(subDir);
                    if (IsForeignOsRidDirectory(subName))
                    {
                        continue;
                    }

                    if (!distDirs.Contains(subDir, BringPaths.PathComparer))
                    {
                        distDirs.Add(subDir);
                    }
                }
            }
            catch (IOException)
            {
                // Ignore transient IO issues when scanning dist/
            }
            catch (UnauthorizedAccessException)
            {
                // Ignore unreadable subdirectories
            }

            if (TryFindRunnableInDirectories(distDirs, expectedStems, out string distExe))
            {
                return distExe;
            }
        }

        // 3. Fallback: dotnet publish -c Release -r <rid> outputs under bin/Release/net10.0/<rid>/publish
        List<string> publishDirs = [];
        if (TryDetectGameCsproj(fullDir, manifest, out string csprojPath))
        {
            string? csprojDir = Path.GetDirectoryName(csprojPath);
            if (!string.IsNullOrWhiteSpace(csprojDir))
            {
                string csprojBinPublish = Path.Combine(csprojDir, "bin", "Release", "net10.0");
                if (Directory.Exists(csprojBinPublish))
                {
                    AddCurrentOsRidSubdirs(publishDirs, csprojBinPublish, tailSubdir: "publish");
                }
            }
        }

        string rootBinPublish = Path.Combine(fullDir, "bin", "Release", "net10.0");
        if (Directory.Exists(rootBinPublish))
        {
            AddCurrentOsRidSubdirs(publishDirs, rootBinPublish, tailSubdir: "publish");
        }

        if (publishDirs.Count > 0 && TryFindRunnableInDirectories(publishDirs, expectedStems, out string publishExe))
        {
            return publishExe;
        }

        return null;
    }

    public static void WriteAllTextAtomic(string targetPath, string content)
    {
        string fullPath = Path.GetFullPath(targetPath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmpPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmpPath, content, Utf8NoBom);
            File.Move(tmpPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpPath))
            {
                try
                {
                    File.Delete(tmpPath);
                }
                catch (IOException)
                {
                    // Best-effort cleanup
                }
            }
        }
    }

    public static ReadOnlySpan<byte> StripUtf8Bom(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        {
            return data[3..];
        }

        return data;
    }

    private static bool TryNormalizeExplicitWorkspace(string? raw, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = "level";
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.Equals("level", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "level";
            return true;
        }

        if (trimmed.Equals("vfx", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "vfx";
            return true;
        }

        if (trimmed.Equals("ui", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "ui";
            return true;
        }

        normalized = "level";
        return false;
    }

    private static void StripDeprecatedExtensionKeys(Dictionary<string, JsonElement>? extensionData)
    {
        if (extensionData == null || extensionData.Count == 0)
        {
            return;
        }

        List<string>? toRemove = null;
        foreach (string key in extensionData.Keys)
        {
            if (key.Equals("assets_dir", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("raw_assets_dir", StringComparison.OrdinalIgnoreCase))
            {
                toRemove ??= [];
                toRemove.Add(key);
            }
        }

        if (toRemove != null)
        {
            foreach (string key in toRemove)
            {
                extensionData.Remove(key);
            }
        }
    }

    private static List<string> BuildExpectedExecutableStems(BringProjectManifest? manifest)
    {
        List<string> stems = [];
        if (manifest == null)
        {
            return stems;
        }

        if (!string.IsNullOrWhiteSpace(manifest.ProjectFile))
        {
            string projFile = manifest.ProjectFile.Replace('\\', '/');
            string projStem = Path.GetFileNameWithoutExtension(projFile).Trim();
            AddUniqueStem(stems, projStem);
        }

        if (!string.IsNullOrWhiteSpace(manifest.Name))
        {
            string rawName = manifest.Name.Trim();
            AddUniqueStem(stems, rawName);

            string compactName = StripWhitespace(rawName);
            AddUniqueStem(stems, compactName);
        }

        return stems;
    }

    private static void AddUniqueStem(List<string> stems, string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return;
        }

        foreach (string existing in stems)
        {
            if (existing.Equals(candidate, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        stems.Add(candidate);
    }

    private static string StripWhitespace(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (!char.IsWhiteSpace(c))
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static void AddCurrentOsRidSubdirs(List<string> dirs, string rootDir, string? tailSubdir)
    {
        Architecture arch = RuntimeInformation.OSArchitecture;
        if (OperatingSystem.IsWindows())
        {
            if (arch == Architecture.Arm64)
            {
                AddDirectoryIfExists(dirs, CombineOptionalTail(rootDir, "win-arm64", tailSubdir));
                AddDirectoryIfExists(dirs, CombineOptionalTail(rootDir, "win-x64", tailSubdir));
            }
            else
            {
                AddDirectoryIfExists(dirs, CombineOptionalTail(rootDir, "win-x64", tailSubdir));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (arch == Architecture.Arm64)
            {
                AddDirectoryIfExists(dirs, CombineOptionalTail(rootDir, "osx-arm64", tailSubdir));
                AddDirectoryIfExists(dirs, CombineOptionalTail(rootDir, "osx-x64", tailSubdir));
            }
            else
            {
                AddDirectoryIfExists(dirs, CombineOptionalTail(rootDir, "osx-x64", tailSubdir));
            }
        }
        else
        {
            if (arch == Architecture.Arm64)
            {
                AddDirectoryIfExists(dirs, CombineOptionalTail(rootDir, "linux-arm64", tailSubdir));
            }
            else
            {
                AddDirectoryIfExists(dirs, CombineOptionalTail(rootDir, "linux-x64", tailSubdir));
            }
        }
    }

    private static string CombineOptionalTail(string rootDir, string rid, string? tailSubdir)
    {
        return tailSubdir == null
            ? Path.Combine(rootDir, rid)
            : Path.Combine(rootDir, rid, tailSubdir);
    }

    private static bool IsForeignOsRidDirectory(string dirName)
    {
        if (string.IsNullOrEmpty(dirName))
        {
            return false;
        }

        Architecture arch = RuntimeInformation.OSArchitecture;
        if (OperatingSystem.IsWindows())
        {
            return MatchesRidDirectoryName(dirName, "linux-x64") ||
                   MatchesRidDirectoryName(dirName, "linux-arm64") ||
                   MatchesRidDirectoryName(dirName, "osx-arm64") ||
                   MatchesRidDirectoryName(dirName, "osx-x64") ||
                   (arch != Architecture.Arm64 && MatchesRidDirectoryName(dirName, "win-arm64"));
        }

        if (OperatingSystem.IsMacOS())
        {
            return MatchesRidDirectoryName(dirName, "win-x64") ||
                   MatchesRidDirectoryName(dirName, "win-arm64") ||
                   MatchesRidDirectoryName(dirName, "linux-x64") ||
                   MatchesRidDirectoryName(dirName, "linux-arm64") ||
                   (arch != Architecture.Arm64 && MatchesRidDirectoryName(dirName, "osx-arm64"));
        }

        return MatchesRidDirectoryName(dirName, "win-x64") ||
               MatchesRidDirectoryName(dirName, "win-arm64") ||
               MatchesRidDirectoryName(dirName, "osx-arm64") ||
               MatchesRidDirectoryName(dirName, "osx-x64") ||
               (arch == Architecture.Arm64
                   ? MatchesRidDirectoryName(dirName, "linux-x64")
                   : MatchesRidDirectoryName(dirName, "linux-arm64"));
    }

    private static bool MatchesRidDirectoryName(string dirName, string rid)
    {
        return dirName.Equals(rid, StringComparison.OrdinalIgnoreCase) ||
               dirName.EndsWith($"-{rid}", StringComparison.OrdinalIgnoreCase) ||
               dirName.EndsWith($"_{rid}", StringComparison.OrdinalIgnoreCase);
    }

    private static void AddDirectoryIfExists(List<string> dirs, string dir)
    {
        if (Directory.Exists(dir) && !dirs.Contains(dir, BringPaths.PathComparer))
        {
            dirs.Add(dir);
        }
    }

    private static bool TryFindRunnableInDirectories(List<string> searchDirs, List<string> expectedStems, out string exePath)
    {
        exePath = string.Empty;

        // Pass 1: Prefer a runnable binary matching the expected stem derived from ProjectFile or Name
        if (expectedStems.Count > 0)
        {
            foreach (string dir in searchDirs)
            {
                if (TryFindRunnableInDirectory(dir, expectedStems, out exePath))
                {
                    return true;
                }
            }
        }

        // Pass 2: Fall back to the first runnable non-tool binary
        foreach (string dir in searchDirs)
        {
            if (TryFindRunnableInDirectory(dir, expectedStems: null, out exePath))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindRunnableInDirectory(string dir, List<string>? expectedStems, out string exePath)
    {
        exePath = string.Empty;
        string[] files;
        try
        {
            files = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        SortPathsDeterministically(files);
        foreach (string file in files)
        {
            string fileName = Path.GetFileName(file);
            string stem = Path.GetFileNameWithoutExtension(fileName);
            if (IsSkippedToolOrTestExecutable(stem) ||
                IsSkippedToolOrTestExecutable(fileName) ||
                !IsPlatformRunnableFile(file))
            {
                continue;
            }

            if (expectedStems != null)
            {
                string matchStem = OperatingSystem.IsWindows() ? stem : fileName;
                bool matched = false;
                foreach (string expected in expectedStems)
                {
                    if (matchStem.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    continue;
                }
            }

            exePath = Path.GetFullPath(file);
            return true;
        }

        return false;
    }

    private static bool TryFindGameCsprojInDirectory(string dir, out string csprojPath)
    {
        csprojPath = string.Empty;
        try
        {
            string[] files = Directory.GetFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly);
            SortPathsDeterministically(files);

            foreach (string file in files)
            {
                string fileName = Path.GetFileName(file);
                string stem = Path.GetFileNameWithoutExtension(fileName);
                if (IsIgnoredCsproj(fileName) || IsSkippedToolOrTestExecutable(stem))
                {
                    continue;
                }

                csprojPath = Path.GetFullPath(file);
                return true;
            }
        }
        catch (IOException)
        {
            // Ignore transient IO issues
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore unreadable directories
        }

        return false;
    }

    private static bool IsIgnoredCsproj(string fileName)
    {
        foreach (string ignored in IgnoredCsprojFileNames)
        {
            if (fileName.Equals(ignored, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void SortPathsDeterministically(string[] paths)
    {
        Array.Sort(paths, static (a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a), Path.GetFileName(b));
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a, b);
        });
    }

    private static bool IsUnixExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsSkippedToolOrTestExecutable(string stem)
    {
        foreach (string ignored in IgnoredExeNames)
        {
            if (stem.Equals(ignored, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (stem.Contains("SimTests", StringComparison.OrdinalIgnoreCase) ||
            stem.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase) ||
            stem.EndsWith("Tests", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string? FindPrimaryCsproj(
        string projectDir,
        string srcDir,
        out bool referencesBringEngine,
        out string? assemblyName)
    {
        referencesBringEngine = false;
        assemblyName = null;

        List<string> candidates = [];
        if (Directory.Exists(srcDir))
        {
            candidates.AddRange(Directory.GetFiles(srcDir, "*.csproj", SearchOption.TopDirectoryOnly));
            try
            {
                string[] subDirs = Directory.GetDirectories(srcDir);
                SortPathsDeterministically(subDirs);
                foreach (string subDir in subDirs)
                {
                    string subName = Path.GetFileName(subDir);
                    if (subName.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                        subName.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                        subName.Equals(".git", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    candidates.AddRange(Directory.GetFiles(subDir, "*.csproj", SearchOption.TopDirectoryOnly));
                }
            }
            catch (IOException)
            {
                // Ignore transient IO issues
            }
            catch (UnauthorizedAccessException)
            {
                // Ignore unreadable subdirectories
            }
        }

        candidates.AddRange(Directory.GetFiles(projectDir, "*.csproj", SearchOption.TopDirectoryOnly));
        candidates.Sort(static (a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a), Path.GetFileName(b));
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a, b);
        });

        string? fallback = null;
        foreach (string csproj in candidates)
        {
            string fileName = Path.GetFileName(csproj);
            string stem = Path.GetFileNameWithoutExtension(fileName);
            if (IsIgnoredCsproj(fileName) || IsSkippedToolOrTestExecutable(stem))
            {
                continue;
            }

            fallback ??= csproj;

            try
            {
                string xmlText = File.ReadAllText(csproj);
                if (xmlText.Contains("BringEngine.csproj", StringComparison.OrdinalIgnoreCase))
                {
                    referencesBringEngine = true;
                    assemblyName = ExtractAssemblyNameFromCsproj(xmlText) ?? stem;
                    return csproj;
                }
            }
            catch (IOException)
            {
                // Ignore unreadable csproj
            }
        }

        if (fallback != null)
        {
            try
            {
                assemblyName = ExtractAssemblyNameFromCsproj(File.ReadAllText(fallback))
                    ?? Path.GetFileNameWithoutExtension(fallback);
            }
            catch (IOException)
            {
                assemblyName = Path.GetFileNameWithoutExtension(fallback);
            }
        }

        return fallback;
    }

    private static string? ExtractAssemblyNameFromCsproj(string xmlText)
    {
        try
        {
            XDocument doc = XDocument.Parse(xmlText);
            string? value = doc.Descendants("AssemblyName").FirstOrDefault()?.Value.Trim();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }

    private static string ExtractVersionFromSdkProps(string sdkPropsPath)
    {
        try
        {
            XDocument doc = XDocument.Load(sdkPropsPath);
            string? dirValue = doc.Descendants("BringEngineDir").FirstOrDefault()?.Value.Trim();
            if (string.IsNullOrWhiteSpace(dirValue))
            {
                return string.Empty;
            }

            string[] segments = dirValue.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            for (int i = segments.Length - 1; i >= 0; i--)
            {
                string seg = segments[i];
                if (SemVerSegmentRegex().IsMatch(seg))
                {
                    return NormalizeVersion(seg);
                }
            }
        }
        catch
        {
            // Malformed XML falls back to empty version
        }

        return string.Empty;
    }

    private static string? ExtractTitleFromGameJson(string gameJsonPath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(gameJsonPath);
            ReadOnlySpan<byte> utf8 = StripUtf8Bom(bytes);
            using JsonDocument doc = JsonDocument.Parse(utf8.ToArray(), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("window", out JsonElement win) &&
                win.ValueKind == JsonValueKind.Object &&
                win.TryGetProperty("title", out JsonElement title) &&
                title.ValueKind == JsonValueKind.String)
            {
                string? text = title.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Trim();
                }
            }
        }
        catch
        {
            // Malformed game.json falls back cleanly
        }

        return null;
    }

    private static string FindFirstLevelScene(string projectDir)
    {
        string assetsDir = Path.Combine(projectDir, "assets");
        if (!Directory.Exists(assetsDir))
        {
            return string.Empty;
        }

        try
        {
            // Prefer canonical assets/scenes/*.blevel.json (with main.blevel.json first if present)
            string scenesDir = Path.Combine(assetsDir, "scenes");
            if (Directory.Exists(scenesDir))
            {
                string[] canonicalScenes = Directory.GetFiles(scenesDir, "*.blevel.json", SearchOption.TopDirectoryOnly);
                if (canonicalScenes.Length > 0)
                {
                    SortPathsDeterministically(canonicalScenes);
                    foreach (string scene in canonicalScenes)
                    {
                        if (Path.GetFileName(scene).Equals("main.blevel.json", StringComparison.OrdinalIgnoreCase))
                        {
                            return ToRelativeForwardSlash(projectDir, scene);
                        }
                    }

                    return ToRelativeForwardSlash(projectDir, canonicalScenes[0]);
                }
            }

            string[] levels = Directory.GetFiles(assetsDir, "*.blevel.json", SearchOption.AllDirectories);
            if (levels.Length == 0)
            {
                return string.Empty;
            }

            Array.Sort(levels, static (a, b) =>
            {
                int cmp = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a, b);
            });
            return ToRelativeForwardSlash(projectDir, levels[0]);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ToRelativeForwardSlash(string baseDir, string fullPath)
    {
        return Path.GetRelativePath(baseDir, fullPath).Replace('\\', '/');
    }

    [GeneratedRegex(@"^[vV]?\d+\.\d+\.\d+([\-+][0-9A-Za-z\.\-]+)?$")]
    private static partial Regex SemVerSegmentRegex();
}
