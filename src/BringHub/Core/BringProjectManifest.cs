using System.Globalization;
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

    private static readonly HashSet<string> NonExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".so", ".dylib", ".pdb", ".json", ".bpack", ".bproj", ".txt", ".md",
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

    [JsonPropertyName("assets_dir")]
    public string AssetsDir { get; set; } = "assets";

    [JsonPropertyName("raw_assets_dir")]
    public string RawAssetsDir { get; set; } = "raw_assets";

    [JsonPropertyName("startup_scene")]
    public string StartupScene { get; set; } = string.Empty;

    [JsonPropertyName("default_workspace")]
    public string DefaultWorkspace { get; set; } = "level";

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public static string NormalizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string trimmed = raw.Trim();
        while (trimmed.Length > 0 && (trimmed[0] == 'v' || trimmed[0] == 'V'))
        {
            trimmed = trimmed[1..];
        }

        return trimmed.Trim();
    }

    public static string FormatTag(string? raw)
    {
        string normalized = NormalizeVersion(raw);
        return string.IsNullOrEmpty(normalized) ? string.Empty : $"v{normalized}";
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

            parsed.EngineVersion = NormalizeVersion(parsed.EngineVersion);
            if (string.IsNullOrWhiteSpace(parsed.Name))
            {
                parsed.Name = Path.GetFileNameWithoutExtension(bprojPath);
            }

            if (string.IsNullOrWhiteSpace(parsed.AssetsDir))
            {
                parsed.AssetsDir = "assets";
            }

            if (string.IsNullOrWhiteSpace(parsed.DefaultWorkspace))
            {
                parsed.DefaultWorkspace = "level";
            }

            manifest = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON in '{bprojPath}': {ex.Message}";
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

        manifest.EngineVersion = NormalizeVersion(manifest.EngineVersion);
        if (string.IsNullOrWhiteSpace(manifest.AssetsDir))
        {
            manifest.AssetsDir = "assets";
        }

        if (string.IsNullOrWhiteSpace(manifest.DefaultWorkspace))
        {
            manifest.DefaultWorkspace = "level";
        }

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

        Array.Sort(matches, static (a, b) =>
            StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a), Path.GetFileName(b)));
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
            AssetsDir = "assets",
            RawAssetsDir = "raw_assets",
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

    public static string? DetectGameExe(string projectDir, BringProjectManifest? manifest)
    {
        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
        {
            return null;
        }

        string fullDir = BringPaths.NormalizeDirectoryPath(projectDir);

        if (manifest != null && !string.IsNullOrWhiteSpace(manifest.GameExe))
        {
            string candidate = Path.IsPathRooted(manifest.GameExe)
                ? manifest.GameExe
                : Path.GetFullPath(Path.Combine(fullDir, manifest.GameExe));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        string distDir = Path.Combine(fullDir, "dist");
        if (!Directory.Exists(distDir))
        {
            return null;
        }

        string? preferredStem = null;
        if (manifest != null && !string.IsNullOrWhiteSpace(manifest.ProjectFile))
        {
            preferredStem = Path.GetFileNameWithoutExtension(manifest.ProjectFile);
        }

        List<(string Path, int Depth, bool Preferred)> candidates = [];
        CollectExeCandidates(distDir, depth: 0, preferredStem, candidates);

        try
        {
            foreach (string subDir in Directory.GetDirectories(distDir))
            {
                CollectExeCandidates(subDir, depth: 1, preferredStem, candidates);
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

        if (candidates.Count == 0)
        {
            return null;
        }

        candidates.Sort(static (a, b) =>
        {
            int prefCmp = b.Preferred.CompareTo(a.Preferred);
            if (prefCmp != 0)
            {
                return prefCmp;
            }

            int depthCmp = a.Depth.CompareTo(b.Depth);
            if (depthCmp != 0)
            {
                return depthCmp;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(
                Path.GetFileName(a.Path),
                Path.GetFileName(b.Path));
        });

        return candidates[0].Path;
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

    private static void CollectExeCandidates(
        string dir,
        int depth,
        string? preferredStem,
        List<(string Path, int Depth, bool Preferred)> candidates)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly);
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        foreach (string file in files)
        {
            string fileName = Path.GetFileName(file);
            string ext = Path.GetExtension(fileName);
            string stem = Path.GetFileNameWithoutExtension(fileName);

            if (OperatingSystem.IsWindows())
            {
                if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }
            else
            {
                if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(ext) && NonExecutableExtensions.Contains(ext))
                {
                    continue;
                }

                if (!IsUnixExecutable(file))
                {
                    continue;
                }
            }

            if (IsSkippedToolOrTestExecutable(stem))
            {
                continue;
            }

            bool preferred = !string.IsNullOrWhiteSpace(preferredStem) &&
                             stem.Equals(preferredStem, StringComparison.OrdinalIgnoreCase);
            candidates.Add((Path.GetFullPath(file), depth, preferred));
        }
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
        }

        candidates.AddRange(Directory.GetFiles(projectDir, "*.csproj", SearchOption.TopDirectoryOnly));
        candidates.Sort(static (a, b) =>
            StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a), Path.GetFileName(b)));

        string? fallback = null;
        foreach (string csproj in candidates)
        {
            string stem = Path.GetFileNameWithoutExtension(csproj);
            if (IsSkippedToolOrTestExecutable(stem))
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
            string[] levels = Directory.GetFiles(assetsDir, "*.blevel.json", SearchOption.AllDirectories);
            if (levels.Length == 0)
            {
                return string.Empty;
            }

            Array.Sort(levels, StringComparer.OrdinalIgnoreCase);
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
