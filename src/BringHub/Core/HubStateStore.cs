using System.Text.Json;
using System.Text.Json.Serialization;

namespace BringHub.Core;

public sealed class HubProjectEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("project_dir")]
    public string ProjectDir { get; set; } = string.Empty;

    [JsonPropertyName("bproj_path")]
    public string? BprojPath { get; set; }

    [JsonPropertyName("engine_version")]
    public string EngineVersion { get; set; } = string.Empty;

    [JsonPropertyName("last_opened_utc")]
    public DateTimeOffset? LastOpenedUtc { get; set; }

    [JsonPropertyName("favorite")]
    public bool Favorite { get; set; }
}

public sealed class HubState
{
    public const string DefaultEngineRepo = "bratyxd/bring-engine";

    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("projects")]
    public List<HubProjectEntry> Projects { get; set; } = [];

    [JsonPropertyName("default_projects_dir")]
    public string DefaultProjectsDir { get; set; } = string.Empty;

    [JsonPropertyName("engine_repo")]
    public string EngineRepo { get; set; } = DefaultEngineRepo;
}

public sealed record DiscoveredProject(
    string ProjectDir,
    string? BprojPath,
    BringProjectManifest Manifest,
    bool IsLegacy);

public sealed class HubStateStore
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly HashSet<string> SkippedScanDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".vs", ".vscode", ".idea",
        "bin", "obj", "build", "dist", "node_modules", "assets", "raw_assets", "bundles", "TestResults",
    };

    private readonly BringPaths _paths;

    public HubStateStore(BringPaths? paths = null)
    {
        _paths = paths ?? BringPaths.Default;
    }

    public HubState Load()
    {
        HubState? loaded = null;
        if (File.Exists(_paths.HubStateFilePath))
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(_paths.HubStateFilePath);
                ReadOnlySpan<byte> utf8 = BringProjectManifest.StripUtf8Bom(bytes);
                if (!utf8.IsEmpty)
                {
                    loaded = JsonSerializer.Deserialize<HubState>(utf8, ReadOptions);
                }
            }
            catch
            {
                loaded = null;
            }
        }

        loaded ??= new HubState();
        loaded.Projects ??= [];

        if (string.IsNullOrWhiteSpace(loaded.DefaultProjectsDir))
        {
            loaded.DefaultProjectsDir = _paths.DefaultProjectsDir;
        }

        if (string.IsNullOrWhiteSpace(loaded.EngineRepo))
        {
            loaded.EngineRepo = HubState.DefaultEngineRepo;
        }

        // Deduplicate & normalize project entries cleanly
        var seen = new HashSet<string>(BringPaths.PathComparer);
        List<HubProjectEntry> cleaned = [];
        foreach (HubProjectEntry entry in loaded.Projects)
        {
            if (string.IsNullOrWhiteSpace(entry.ProjectDir))
            {
                continue;
            }

            string normalizedDir;
            try
            {
                normalizedDir = BringPaths.NormalizeDirectoryPath(entry.ProjectDir);
            }
            catch
            {
                continue;
            }

            if (!seen.Add(normalizedDir))
            {
                continue;
            }

            entry.ProjectDir = normalizedDir;
            entry.EngineVersion = BringProjectManifest.NormalizeVersion(entry.EngineVersion);
            if (!string.IsNullOrWhiteSpace(entry.BprojPath))
            {
                try
                {
                    entry.BprojPath = Path.GetFullPath(entry.BprojPath);
                }
                catch
                {
                    entry.BprojPath = null;
                }
            }

            cleaned.Add(entry);
        }

        loaded.Projects = cleaned;
        return loaded;
    }

    public void Save(HubState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrWhiteSpace(state.DefaultProjectsDir))
        {
            state.DefaultProjectsDir = _paths.DefaultProjectsDir;
        }

        if (string.IsNullOrWhiteSpace(state.EngineRepo))
        {
            state.EngineRepo = HubState.DefaultEngineRepo;
        }

        string json = JsonSerializer.Serialize(state, WriteOptions) + "\n";
        BringProjectManifest.WriteAllTextAtomic(_paths.HubStateFilePath, json);
    }

    public static HubProjectEntry UpsertProject(
        HubState state,
        string projectDir,
        BringProjectManifest manifest,
        string? bprojPath,
        bool touchLastOpened = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(manifest);

        string normalizedDir = BringPaths.NormalizeDirectoryPath(projectDir);
        string? fullBproj = string.IsNullOrWhiteSpace(bprojPath) ? null : Path.GetFullPath(bprojPath);
        string normalizedVer = BringProjectManifest.NormalizeVersion(manifest.EngineVersion);

        HubProjectEntry? existing = state.Projects.FirstOrDefault(p =>
            string.Equals(p.ProjectDir, normalizedDir, BringPaths.PathComparison));

        if (existing != null)
        {
            existing.Name = string.IsNullOrWhiteSpace(manifest.Name)
                ? Path.GetFileName(normalizedDir)
                : manifest.Name;
            existing.BprojPath = fullBproj;
            existing.EngineVersion = normalizedVer;
            if (touchLastOpened)
            {
                existing.LastOpenedUtc = DateTimeOffset.UtcNow;
            }

            return existing;
        }

        var entry = new HubProjectEntry
        {
            Name = string.IsNullOrWhiteSpace(manifest.Name)
                ? Path.GetFileName(normalizedDir)
                : manifest.Name,
            ProjectDir = normalizedDir,
            BprojPath = fullBproj,
            EngineVersion = normalizedVer,
            LastOpenedUtc = touchLastOpened ? DateTimeOffset.UtcNow : null,
            Favorite = false,
        };
        state.Projects.Add(entry);
        return entry;
    }

    public static bool RemoveProject(HubState state, string projectDir)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            return false;
        }

        string normalizedDir = BringPaths.NormalizeDirectoryPath(projectDir);
        int removed = state.Projects.RemoveAll(p =>
            string.Equals(p.ProjectDir, normalizedDir, BringPaths.PathComparison));
        return removed > 0;
    }

    public static List<DiscoveredProject> ScanFolderForProjects(string rootDir, int maxDepth = 3)
    {
        List<DiscoveredProject> results = [];
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
        {
            return results;
        }

        string fullRoot = BringPaths.NormalizeDirectoryPath(rootDir);
        var visited = new HashSet<string>(BringPaths.PathComparer);
        ScanDirectoryRecursive(fullRoot, depth: 0, maxDepth: Math.Max(0, maxDepth), visited, results);
        results.Sort(static (a, b) =>
            StringComparer.OrdinalIgnoreCase.Compare(a.Manifest.Name, b.Manifest.Name));
        return results;
    }

    private static void ScanDirectoryRecursive(
        string currentDir,
        int depth,
        int maxDepth,
        HashSet<string> visited,
        List<DiscoveredProject> results)
    {
        if (!visited.Add(currentDir))
        {
            return;
        }

        string? bproj = BringProjectManifest.FindInDirectory(currentDir);
        if (bproj != null)
        {
            if (BringProjectManifest.TryLoadFromFile(bproj, out BringProjectManifest? manifest, out _) && manifest != null)
            {
                results.Add(new DiscoveredProject(currentDir, bproj, manifest, IsLegacy: false));
                return;
            }
        }
        else if (BringProjectManifest.DetectLegacyProject(currentDir, out BringProjectManifest? legacyManifest) &&
                 legacyManifest != null)
        {
            results.Add(new DiscoveredProject(currentDir, BprojPath: null, legacyManifest, IsLegacy: true));
            return;
        }

        if (depth >= maxDepth)
        {
            return;
        }

        string[] subDirs;
        try
        {
            subDirs = Directory.GetDirectories(currentDir);
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
        foreach (string subDir in subDirs)
        {
            string name = Path.GetFileName(subDir);
            if (string.IsNullOrEmpty(name) || SkippedScanDirs.Contains(name))
            {
                continue;
            }

            // Skip hidden directories except when explicitly scanning a root
            if (name.StartsWith('.') && depth > 0)
            {
                continue;
            }

            ScanDirectoryRecursive(
                BringPaths.NormalizeDirectoryPath(subDir),
                depth + 1,
                maxDepth,
                visited,
                results);
        }
    }
}
