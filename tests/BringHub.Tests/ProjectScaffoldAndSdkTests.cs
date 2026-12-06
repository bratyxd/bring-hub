using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using BringHub.Core;
using Xunit;

namespace BringHub.Tests;

public sealed class ProjectScaffoldAndSdkTests
{
    [Fact]
    public void CreateNewProject_ScaffoldsCompleteBuildableTree()
    {
        using var tmp = new TempDirScope();
        string parentDir = tmp.CreateSubDir("projects");
        string fakeSdkDir = tmp.CreateSubDir("sdk", "v0.18.0");

        ScaffoldResult created = ProjectScaffoldService.CreateNewProject(
            parentDir,
            "Cosmic Drifter",
            "v0.18.0",
            fakeSdkDir,
            defaultWorkspace: "level");

        Assert.Equal(Path.Combine(parentDir, "cosmic-drifter"), created.ProjectDir);
        Assert.True(File.Exists(created.BprojPath));
        Assert.Equal("CosmicDrifter.bproj", Path.GetFileName(created.BprojPath));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, ".bring-sdk.props")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, ".gitignore")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "Directory.Build.props")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "game.json")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "assets", "tuning.json")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "assets", "levels", "main.blevel.json")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "raw_assets", ".gitkeep")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "src", "CosmicDrifter.csproj")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "src", "Program.cs")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "README.md")));

        // Verify .bproj loads cleanly
        Assert.True(BringProjectManifest.TryLoadFromFile(created.BprojPath, out BringProjectManifest? loaded, out string err));
        Assert.Equal(string.Empty, err);
        Assert.NotNull(loaded);
        Assert.Equal("Cosmic Drifter", loaded!.Name);
        Assert.Equal("0.18.0", loaded.EngineVersion);
        Assert.Equal("src/CosmicDrifter.csproj", loaded.ProjectFile);
        Assert.Equal("assets/levels/main.blevel.json", loaded.StartupScene);
        Assert.Equal("level", loaded.DefaultWorkspace);

        // Verify starter .blevel.json is valid JSON matching Bring Engine v1 level schema
        using JsonDocument levelDoc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(created.ProjectDir, "assets", "levels", "main.blevel.json")));
        Assert.Equal(1, levelDoc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.True(levelDoc.RootElement.GetProperty("objects").GetArrayLength() >= 2);
        Assert.True(levelDoc.RootElement.GetProperty("colliders").GetArrayLength() >= 1);
        Assert.True(levelDoc.RootElement.GetProperty("markers").GetArrayLength() >= 1);

        // Refusing to overwrite non-empty directory
        Assert.Throws<IOException>(() =>
            ProjectScaffoldService.CreateNewProject(parentDir, "Cosmic Drifter", "v0.18.0", fakeSdkDir));
    }

    [Fact]
    public async Task SdkInstallService_FetchesReleases_InstallsSdkAndEditor_ListsAndUninstalls()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("bring"),
            hubStateDirOverride: tmp.CreateSubDir("state"),
            ridOverride: "win-x64");

        // Build real in-memory SDK zip (with single top-level folder like bring-sdk-v0.18.0/)
        byte[] sdkZipBytes = BuildZipBytes(new Dictionary<string, string>
        {
            ["bring-sdk-v0.18.0/AGENTS.md"] = "# Bring Engine",
            ["bring-sdk-v0.18.0/src/BringEngine/BringEngine.csproj"] = "<Project />",
            ["bring-sdk-v0.18.0/tools/BringEditor/BringEditor.csproj"] = "<Project />",
        });

        string editorExeName = BringPaths.GetExeName("BringEditor");
        byte[] editorZipBytes = BuildZipBytes(new Dictionary<string, string>
        {
            [editorExeName] = "editor-binary-stub",
            ["Shaders/imgui.hlsl"] = "// shader",
        });

        string releasesJson = """
        [
          {
            "tag_name": "v0.18.0",
            "name": "Bring Engine v0.18.0",
            "draft": false,
            "prerelease": false,
            "published_at": "2026-12-01T10:00:00Z",
            "html_url": "https://github.com/bratyxd/bring-engine/releases/tag/v0.18.0",
            "assets": [
              {
                "name": "bring-sdk-v0.18.0.zip",
                "browser_download_url": "https://example.test/bring-sdk-v0.18.0.zip"
              },
              {
                "name": "bring-editor-v0.18.0-win-x64.zip",
                "browser_download_url": "https://example.test/bring-editor-v0.18.0-win-x64.zip"
              }
            ]
          },
          {
            "tag_name": "v0.19.0-draft",
            "name": "Draft Release",
            "draft": true,
            "assets": []
          }
        ]
        """;

        using var handler = new FakeHttpHandler(new Dictionary<string, byte[]>
        {
            ["https://api.github.com/repos/bratyxd/bring-engine/releases?per_page=20"] = Encoding.UTF8.GetBytes(releasesJson),
            ["https://example.test/bring-sdk-v0.18.0.zip"] = sdkZipBytes,
            ["https://example.test/bring-editor-v0.18.0-win-x64.zip"] = editorZipBytes,
        });
        using var http = new HttpClient(handler);

        var service = new SdkInstallService(paths, http);
        List<RemoteReleaseInfo> releases = await service.FetchRemoteReleasesAsync("bratyxd/bring-engine");

        RemoteReleaseInfo rel = Assert.Single(releases);
        Assert.Equal("v0.18.0", rel.Tag);
        Assert.Equal("0.18.0", rel.Version);
        Assert.Equal("https://example.test/bring-sdk-v0.18.0.zip", rel.SdkZipUrl);
        Assert.Equal("https://example.test/bring-editor-v0.18.0-win-x64.zip", rel.EditorZipUrl);

        await service.InstallVersionAsync(rel);

        List<InstalledSdkInfo> installed = service.ListInstalledSdks(computeSizes: true);
        InstalledSdkInfo info = Assert.Single(installed);
        Assert.Equal("v0.18.0", info.Tag);
        Assert.True(info.HasSdk);
        Assert.True(info.HasEditor);
        Assert.True(info.HasEditorSource);
        Assert.True(info.SizeBytes > 0);
        Assert.True(File.Exists(Path.Combine(info.EditorDir, "Shaders", "imgui.hlsl")));

        Assert.True(service.UninstallVersion("v0.18.0"));
        Assert.Empty(service.ListInstalledSdks());
    }

    [Fact]
    public async Task SdkInstallService_RejectsZipSlipTraversalEntries()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("bring"),
            hubStateDirOverride: tmp.CreateSubDir("state"),
            ridOverride: "win-x64");

        byte[] maliciousZip = BuildZipBytes(new Dictionary<string, string>
        {
            ["../../escaped.txt"] = "bad",
        });

        using var handler = new FakeHttpHandler(new Dictionary<string, byte[]>
        {
            ["https://example.test/evil-sdk.zip"] = maliciousZip,
        });
        using var http = new HttpClient(handler);
        var service = new SdkInstallService(paths, http);

        var release = new RemoteReleaseInfo(
            Tag: "v0.18.0",
            Version: "0.18.0",
            Name: "Evil",
            PublishedAt: null,
            SdkZipUrl: "https://example.test/evil-sdk.zip",
            EditorZipUrl: null,
            HtmlUrl: string.Empty,
            IsPrerelease: false);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.InstallVersionAsync(release));
    }

    [Theory]
    [InlineData("Star Runner", "star-runner", "StarRunner")]
    [InlineData("2D Platformer!", "2-d-platformer", "Game2DPlatformer")]
    [InlineData("myAwesome_game", "my-awesome-game", "MyAwesomeGame")]
    [InlineData("   ", "bring-game", "BringGame")]
    public void ProjectScaffold_NameConversion_HandlesEdgeCases(string raw, string expectedKebab, string expectedPascal)
    {
        Assert.Equal(expectedKebab, ProjectScaffoldService.ToKebabCase(raw));
        Assert.Equal(expectedPascal, ProjectScaffoldService.ToPascalIdentifier(raw));
    }

    [Fact]
    public void BringPaths_RejectsPathTraversalTags_AndFormatsSizes()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(bringHomeOverride: tmp.Root);

        Assert.Throws<ArgumentException>(() => paths.GetSdkDir("../evil"));
        Assert.Throws<ArgumentException>(() => paths.GetSdkDir("v0.18.0/sub"));
        Assert.Throws<ArgumentException>(() => paths.GetSdkDir(""));

        Assert.EndsWith(Path.Combine("sdk", "v0.18.0"), paths.GetSdkDir("0.18.0"));
        Assert.Equal("0 B", SdkInstallService.FormatByteSize(0));
        Assert.Equal("512 B", SdkInstallService.FormatByteSize(512));
        Assert.Equal("1.5 KB", SdkInstallService.FormatByteSize(1536));
    }

    private static byte[] BuildZipBytes(Dictionary<string, string> entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (KeyValuePair<string, string> kv in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(kv.Key);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(kv.Value);
            }
        }

        return ms.ToArray();
    }

    private sealed class FakeHttpHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _responses;

        public FakeHttpHandler(Dictionary<string, byte[]> responses)
        {
            _responses = responses;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? string.Empty;
            if (_responses.TryGetValue(url, out byte[]? payload))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload),
                };
                return Task.FromResult(resp);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
