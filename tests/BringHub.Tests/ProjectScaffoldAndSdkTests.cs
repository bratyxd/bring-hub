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
    public void CreateNewProject_ScaffoldsCanonicalThreeFolderTree()
    {
        using var tmp = new TempDirScope();
        string parentDir = tmp.CreateSubDir("projects");
        string fakeSdkDir = tmp.CreateSubDir("sdk", "v0.20.0");

        ScaffoldResult created = ProjectScaffoldService.CreateNewProject(
            parentDir,
            "Cosmic Drifter",
            "v0.20.0",
            fakeSdkDir,
            defaultWorkspace: "level");

        Assert.Equal(Path.Combine(parentDir, "cosmic-drifter"), created.ProjectDir);
        Assert.True(File.Exists(created.BprojPath));
        Assert.Equal("CosmicDrifter.bproj", Path.GetFileName(created.BprojPath));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, ".bring-sdk.props")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, ".gitignore")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "Directory.Build.props")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "game.json")));

        // Canonical 3-folder layout: raw_assets/common/, assets/{scenes,looks,vfx,ui,shaders,audio}/, bundles/
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "raw_assets", "common", "pack.json")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "assets", "tuning.json")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "assets", "scenes", "main.blevel.json")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "assets", "looks", "default.look.json")));
        Assert.True(Directory.Exists(Path.Combine(created.ProjectDir, "assets", "vfx")));
        Assert.True(Directory.Exists(Path.Combine(created.ProjectDir, "assets", "ui")));
        Assert.True(Directory.Exists(Path.Combine(created.ProjectDir, "assets", "shaders")));
        Assert.True(Directory.Exists(Path.Combine(created.ProjectDir, "assets", "audio")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "bundles", ".gitkeep")));
        Assert.False(Directory.Exists(Path.Combine(created.ProjectDir, "assets", "levels")));

        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "src", "CosmicDrifter.csproj")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "src", "Program.cs")));
        Assert.True(File.Exists(Path.Combine(created.ProjectDir, "README.md")));

        // Verify .bproj loads cleanly and omits deprecated assets_dir / raw_assets_dir keys
        using (JsonDocument bprojDoc = JsonDocument.Parse(File.ReadAllText(created.BprojPath)))
        {
            JsonElement root = bprojDoc.RootElement;
            Assert.False(root.TryGetProperty("assets_dir", out _));
            Assert.False(root.TryGetProperty("raw_assets_dir", out _));
            Assert.Equal("assets/scenes/main.blevel.json", root.GetProperty("startup_scene").GetString());
            Assert.Equal("src/CosmicDrifter.csproj", root.GetProperty("project_file").GetString());
            Assert.Equal("0.20.0", root.GetProperty("engine_version").GetString());
            Assert.Equal("level", root.GetProperty("default_workspace").GetString());
        }

        Assert.True(BringProjectManifest.TryLoadFromFile(created.BprojPath, out BringProjectManifest? loaded, out string err));
        Assert.Equal(string.Empty, err);
        Assert.NotNull(loaded);
        Assert.Equal("Cosmic Drifter", loaded!.Name);
        Assert.Equal("0.20.0", loaded.EngineVersion);
        Assert.Equal("src/CosmicDrifter.csproj", loaded.ProjectFile);
        Assert.Equal("assets/scenes/main.blevel.json", loaded.StartupScene);
        Assert.Equal("level", loaded.DefaultWorkspace);

        // Verify starter raw_assets/common/pack.json is valid JSON
        using (JsonDocument packDoc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(created.ProjectDir, "raw_assets", "common", "pack.json"))))
        {
            Assert.Equal(JsonValueKind.Array, packDoc.RootElement.GetProperty("sprites").ValueKind);
            Assert.Equal(JsonValueKind.Array, packDoc.RootElement.GetProperty("fonts").ValueKind);
        }

        // Verify starter assets/looks/default.look.json is valid JSON
        using (JsonDocument lookDoc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(created.ProjectDir, "assets", "looks", "default.look.json"))))
        {
            Assert.Equal(1, lookDoc.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(JsonValueKind.Object, lookDoc.RootElement.GetProperty("lighting").ValueKind);
            Assert.Equal(JsonValueKind.Object, lookDoc.RootElement.GetProperty("postFx").ValueKind);
        }

        // Verify starter assets/scenes/main.blevel.json is valid JSON matching Bring Engine v0.20.0 level schema
        using (JsonDocument levelDoc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(created.ProjectDir, "assets", "scenes", "main.blevel.json"))))
        {
            Assert.Equal(1, levelDoc.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("assets/looks/default.look.json", levelDoc.RootElement.GetProperty("lookPresetPath").GetString());
            Assert.False(levelDoc.RootElement.TryGetProperty("tilemapPath", out _));
            Assert.True(levelDoc.RootElement.GetProperty("objects").GetArrayLength() >= 2);
            Assert.True(levelDoc.RootElement.GetProperty("colliders").GetArrayLength() >= 1);
            Assert.True(levelDoc.RootElement.GetProperty("markers").GetArrayLength() >= 1);
        }

        // Verify forward-slash MSBuild globs in src/<Game>.csproj copying ../assets/**/* and ../bundles/**/*.bpack (never raw_assets/)
        string csprojText = File.ReadAllText(Path.Combine(created.ProjectDir, "src", "CosmicDrifter.csproj"));
        Assert.Contains("Include=\"../assets/**/*\"", csprojText);
        Assert.Contains("LinkBase=\"assets\"", csprojText);
        Assert.Contains("Include=\"../bundles/**/*.bpack\"", csprojText);
        Assert.Contains("LinkBase=\"bundles\"", csprojText);
        Assert.Contains("../assets/**/*.webp", csprojText);
        Assert.Contains("../assets/**/*.gif", csprojText);
        Assert.Contains("../assets/**/*.psd", csprojText);
        Assert.Contains("../assets/**/*.hdr", csprojText);
        Assert.DoesNotContain("..\\assets", csprojText);
        Assert.DoesNotContain("Include=\"../raw_assets", csprojText);

        // Verify .gitignore covers build/dist/bin/obj and bundles/*.bpack.tmp
        string gitIgnoreText = File.ReadAllText(Path.Combine(created.ProjectDir, ".gitignore"));
        Assert.Contains("bundles/*.bpack.tmp", gitIgnoreText);
        Assert.Contains("/dist/", gitIgnoreText);

        // Refusing to overwrite non-empty directory
        Assert.Throws<IOException>(() =>
            ProjectScaffoldService.CreateNewProject(parentDir, "Cosmic Drifter", "v0.20.0", fakeSdkDir));
    }

    [Fact]
    public async Task SdkInstallService_FetchesReleases_InstallsSdkEditorAndSiblingPacker_ListsAndUninstalls()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("bring"),
            hubStateDirOverride: tmp.CreateSubDir("state"),
            ridOverride: "win-x64");

        // Build real in-memory SDK zip (with single top-level folder like bring-sdk-v0.20.0/)
        byte[] sdkZipBytes = BuildZipBytes(new Dictionary<string, string>
        {
            ["bring-sdk-v0.20.0/AGENTS.md"] = "# Bring Engine",
            ["bring-sdk-v0.20.0/src/BringEngine/BringEngine.csproj"] = "<Project />",
            ["bring-sdk-v0.20.0/tools/BringEditor/BringEditor.csproj"] = "<Project />",
            ["bring-sdk-v0.20.0/tools/BringPacker/BringPacker.csproj"] = "<Project />",
        });

        string editorExeName = BringPaths.GetExeName("BringEditor");
        string packerExeName = BringPaths.GetExeName("BringPacker");
        byte[] editorZipBytes = BuildZipBytes(
            new Dictionary<string, string>
            {
                [editorExeName] = "editor-binary-stub",
                [packerExeName] = "packer-binary-stub",
                ["Shaders/imgui.hlsl"] = "// shader",
                ["editor-version.txt"] = "v0.20.0\n",
            },
            executableEntries: [editorExeName, packerExeName]);

        string releasesJson = """
        [
          {
            "tag_name": "v0.20.0",
            "name": "Bring Engine v0.20.0",
            "draft": false,
            "prerelease": false,
            "published_at": "2026-12-07T10:00:00Z",
            "html_url": "https://github.com/bratyxd/bring-engine/releases/tag/v0.20.0",
            "assets": [
              {
                "name": "bring-sdk-v0.20.0.zip",
                "browser_download_url": "https://example.test/bring-sdk-v0.20.0.zip"
              },
              {
                "name": "bring-editor-v0.20.0-win-x64.zip",
                "browser_download_url": "https://example.test/bring-editor-v0.20.0-win-x64.zip"
              }
            ]
          },
          {
            "tag_name": "v0.21.0-draft",
            "name": "Draft Release",
            "draft": true,
            "assets": []
          }
        ]
        """;

        using var handler = new FakeHttpHandler(new Dictionary<string, byte[]>
        {
            ["https://api.github.com/repos/bratyxd/bring-engine/releases?per_page=20"] = Encoding.UTF8.GetBytes(releasesJson),
            ["https://example.test/bring-sdk-v0.20.0.zip"] = sdkZipBytes,
            ["https://example.test/bring-editor-v0.20.0-win-x64.zip"] = editorZipBytes,
        });
        using var http = new HttpClient(handler);

        var service = new SdkInstallService(paths, http);
        List<RemoteReleaseInfo> releases = await service.FetchRemoteReleasesAsync("bratyxd/bring-engine");

        RemoteReleaseInfo rel = Assert.Single(releases);
        Assert.Equal("v0.20.0", rel.Tag);
        Assert.Equal("0.20.0", rel.Version);
        Assert.Equal("https://example.test/bring-sdk-v0.20.0.zip", rel.SdkZipUrl);
        Assert.Equal("https://example.test/bring-editor-v0.20.0-win-x64.zip", rel.EditorZipUrl);

        await service.InstallVersionAsync(rel);

        List<InstalledSdkInfo> installed = service.ListInstalledSdks(computeSizes: true);
        InstalledSdkInfo info = Assert.Single(installed);
        Assert.Equal("v0.20.0", info.Tag);
        Assert.True(info.HasSdk);
        Assert.True(info.HasEditor);
        Assert.True(info.HasPacker);
        Assert.True(info.HasEditorSource);
        Assert.True(info.SizeBytes > 0);
        Assert.Equal(Path.GetFullPath(paths.GetPackerExePath("v0.20.0")), info.PackerExePath);
        Assert.True(File.Exists(info.PackerExePath));
        Assert.True(File.Exists(Path.Combine(info.EditorDir, "Shaders", "imgui.hlsl")));

        if (!OperatingSystem.IsWindows())
        {
            UnixFileMode editorMode = File.GetUnixFileMode(info.EditorExePath);
            UnixFileMode packerMode = File.GetUnixFileMode(info.PackerExePath);
            Assert.NotEqual(UnixFileMode.None, editorMode & UnixFileMode.UserExecute);
            Assert.NotEqual(UnixFileMode.None, packerMode & UnixFileMode.UserExecute);
        }

        Assert.True(service.UninstallVersion("v0.20.0"));
        Assert.Empty(service.ListInstalledSdks());
    }

    [Fact]
    public async Task SdkInstallService_RejectsMalformedEditorArchive_AndPreservesExistingEditor()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("bring"),
            hubStateDirOverride: tmp.CreateSubDir("state"),
            ridOverride: "win-x64");

        // Pre-populate valid SDK + existing editor install
        string sdkDir = paths.GetSdkDir("v0.20.0");
        Directory.CreateDirectory(Path.Combine(sdkDir, "src", "BringEngine"));
        File.WriteAllText(Path.Combine(sdkDir, "src", "BringEngine", "BringEngine.csproj"), "<Project />");
        Directory.CreateDirectory(paths.GetEditorDir("v0.20.0"));
        File.WriteAllText(paths.GetEditorExePath("v0.20.0"), "existing-good-editor");

        byte[] brokenEditorZip = BuildZipBytes(new Dictionary<string, string>
        {
            ["editor-version.txt"] = "v0.20.0\n",
        });

        using var handler = new FakeHttpHandler(new Dictionary<string, byte[]>
        {
            ["https://example.test/broken-editor.zip"] = brokenEditorZip,
        });
        using var http = new HttpClient(handler);
        var service = new SdkInstallService(paths, http);

        var release = new RemoteReleaseInfo(
            Tag: "v0.20.0",
            Version: "0.20.0",
            Name: "Broken",
            PublishedAt: null,
            SdkZipUrl: null,
            EditorZipUrl: "https://example.test/broken-editor.zip",
            HtmlUrl: string.Empty,
            IsPrerelease: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallVersionAsync(release));
        Assert.Equal("existing-good-editor", File.ReadAllText(paths.GetEditorExePath("v0.20.0")));
    }

    [Fact]
    public void CreateNewProject_SpecialCharactersInName_ProducesValidJsonCSharpAndLooseImageExcludes()
    {
        using var tmp = new TempDirScope();
        string parentDir = tmp.CreateSubDir("projects");
        string fakeSdkDir = tmp.CreateSubDir("sdk", "v0.20.0");

        const string trickyName = "Star\t\"Runner\"\n2 & Co.";
        ScaffoldResult created = ProjectScaffoldService.CreateNewProject(
            parentDir,
            trickyName,
            "v0.20.0",
            fakeSdkDir,
            defaultWorkspace: "level");

        // All JSON outputs must parse cleanly and preserve the exact project name
        using (JsonDocument bprojDoc = JsonDocument.Parse(File.ReadAllText(created.BprojPath)))
        {
            Assert.Equal(trickyName, bprojDoc.RootElement.GetProperty("name").GetString());
        }

        using (JsonDocument gameDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(created.ProjectDir, "game.json"))))
        {
            Assert.Equal(trickyName, gameDoc.RootElement.GetProperty("window").GetProperty("title").GetString());
        }

        using (JsonDocument lookDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(created.ProjectDir, "assets", "looks", "default.look.json"))))
        {
            Assert.Equal($"{trickyName} - Default Look", lookDoc.RootElement.GetProperty("name").GetString());
        }

        using (JsonDocument levelDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(created.ProjectDir, "assets", "scenes", "main.blevel.json"))))
        {
            Assert.Equal($"{trickyName} - Main", levelDoc.RootElement.GetProperty("name").GetString());
        }

        // src/Program.cs must contain a single-line escaped C# interpolated string literal
        string programText = File.ReadAllText(Path.Combine(created.ProjectDir, "src", "Program.cs"));
        string? titleLine = programText
            .Split('\n')
            .FirstOrDefault(static l => l.Contains("powered by {EngineInfo.Name}", StringComparison.Ordinal));
        Assert.NotNull(titleLine);
        Assert.Contains(@"Star\t\""Runner\""\n2 & Co.", titleLine);
        Assert.DoesNotContain("\t", titleLine);

        // src/<Game>.csproj must exclude all loose image extensions checked by BringPacker --verify-no-loose-textures
        string csprojPath = Path.Combine(created.ProjectDir, created.Manifest.ProjectFile.Replace('/', Path.DirectorySeparatorChar));
        string csprojText = File.ReadAllText(csprojPath);
        foreach (string ext in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".tga", ".webp", ".gif", ".psd", ".hdr" })
        {
            Assert.Contains($"../assets/**/*{ext}", csprojText);
        }
    }

    [Fact]
    public async Task SdkInstallService_AtomicRollback_PreservesExistingEditorAndLeavesNoJunk()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("bring"),
            hubStateDirOverride: tmp.CreateSubDir("state"),
            ridOverride: "win-x64");

        // 1. Pre-populate valid SDK + existing editor install
        string sdkDir = paths.GetSdkDir("v0.20.0");
        string editorDir = paths.GetEditorDir("v0.20.0");
        string editorExe = paths.GetEditorExePath("v0.20.0");
        Directory.CreateDirectory(Path.Combine(sdkDir, "src", "BringEngine"));
        File.WriteAllText(Path.Combine(sdkDir, "src", "BringEngine", "BringEngine.csproj"), "<Project />");
        Directory.CreateDirectory(editorDir);
        File.WriteAllText(editorExe, "original-good-editor");
        File.WriteAllText(Path.Combine(editorDir, "keep-me.txt"), "intact");

        // 1a. Cross-platform injected failure during atomic swap (2nd move: staged -> target)
        string replacementSource = tmp.CreateSubDir("replacement-editor");
        File.WriteAllText(Path.Combine(replacementSource, BringPaths.GetExeName("BringEditor")), "new-editor");
        int moveCalls = 0;
        Assert.Throws<IOException>(() =>
            SdkInstallService.ReplaceDirectoryAtomically(
                replacementSource,
                editorDir,
                moveDirectory: (src, dst) =>
                {
                    moveCalls++;
                    // Call 1: stage into parent; Call 2: existing -> backup; Call 3: staged -> target (fail!)
                    if (moveCalls == 3)
                    {
                        throw new IOException("Simulated swap failure");
                    }

                    Directory.Move(src, dst);
                }));

        Assert.Equal("original-good-editor", File.ReadAllText(editorExe));
        Assert.Equal("intact", File.ReadAllText(Path.Combine(editorDir, "keep-me.txt")));
        Assert.DoesNotContain(
            Directory.GetDirectories(sdkDir),
            static d => Path.GetFileName(d).StartsWith(".editor-", StringComparison.Ordinal));

        // 1b. Prebuilt zip replace with locked existing editor file on Windows (fast-fail before damaging editor/)
        if (OperatingSystem.IsWindows())
        {
            string editorExeName = BringPaths.GetExeName("BringEditor");
            byte[] validEditorZip = BuildZipBytes(new Dictionary<string, string>
            {
                [editorExeName] = "replacement-editor-binary",
            });

            using var handler = new FakeHttpHandler(new Dictionary<string, byte[]>
            {
                ["https://example.test/editor.zip"] = validEditorZip,
            });
            using var http = new HttpClient(handler);
            var service = new SdkInstallService(paths, http);
            var release = new RemoteReleaseInfo(
                Tag: "v0.20.0",
                Version: "0.20.0",
                Name: "Update",
                PublishedAt: null,
                SdkZipUrl: null,
                EditorZipUrl: "https://example.test/editor.zip",
                HtmlUrl: string.Empty,
                IsPrerelease: false);

            using (new FileStream(editorExe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Assert.ThrowsAsync<IOException>(() => service.InstallVersionAsync(release));
            }

            Assert.Equal("original-good-editor", File.ReadAllText(editorExe));
            Assert.Equal("intact", File.ReadAllText(Path.Combine(editorDir, "keep-me.txt")));
            Assert.DoesNotContain(
                Directory.GetDirectories(sdkDir),
                static d => Path.GetFileName(d).StartsWith(".editor-", StringComparison.Ordinal));
        }

        // 1c. BuildEditorFromInstalledSdkAsync failure must preserve existing editor/ and clean up staging dirs
        string badEditorCsproj = Path.Combine(sdkDir, "tools", "BringEditor", "BringEditor.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(badEditorCsproj)!);
        File.WriteAllText(badEditorCsproj, "<Project><BrokenXml");

        var buildService = new SdkInstallService(paths);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            buildService.BuildEditorFromInstalledSdkAsync("v0.20.0"));

        Assert.Equal("original-good-editor", File.ReadAllText(editorExe));
        Assert.Equal("intact", File.ReadAllText(Path.Combine(editorDir, "keep-me.txt")));
        Assert.DoesNotContain(
            Directory.GetDirectories(sdkDir),
            static d => Path.GetFileName(d).StartsWith(".editor-", StringComparison.Ordinal) ||
                        Path.GetFileName(d).StartsWith(".packer-", StringComparison.Ordinal));

        // 1d. SDK Step 1 rollback preserving editor/ when swap fails mid-flight
        string replacementSdk = tmp.CreateSubDir("replacement-sdk");
        Directory.CreateDirectory(Path.Combine(replacementSdk, "src", "BringEngine"));
        File.WriteAllText(Path.Combine(replacementSdk, "src", "BringEngine", "BringEngine.csproj"), "<Project New=\"1\" />");
        int sdkMoveCalls = 0;
        Assert.Throws<IOException>(() =>
            SdkInstallService.ReplaceDirectoryAtomically(
                replacementSdk,
                sdkDir,
                preserveChildName: "editor",
                moveDirectory: (src, dst) =>
                {
                    sdkMoveCalls++;
                    // Call 1: stage into SdkRootDir; Call 2: sdkDir -> backup; Call 3: stage -> sdkDir; Call 4: backup/editor -> sdkDir/editor (fail!)
                    if (sdkMoveCalls == 4)
                    {
                        throw new IOException("Simulated preserved-editor move failure");
                    }

                    Directory.Move(src, dst);
                }));

        Assert.Equal("<Project />", File.ReadAllText(Path.Combine(sdkDir, "src", "BringEngine", "BringEngine.csproj")));
        Assert.Equal("original-good-editor", File.ReadAllText(editorExe));
        Assert.Equal("intact", File.ReadAllText(Path.Combine(editorDir, "keep-me.txt")));
        Assert.DoesNotContain(
            Directory.GetDirectories(paths.SdkRootDir),
            static d => Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("../../escaped.txt")]
    [InlineData(@"..\..\evil.txt")]
    [InlineData("../sdk-extract-evil/pwn.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/evil.txt")]
    [InlineData("../../evil/")]
    public async Task SdkInstallService_RejectsZipSlipTraversalEntries(string maliciousEntry)
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("bring"),
            hubStateDirOverride: tmp.CreateSubDir("state"),
            ridOverride: "win-x64");

        byte[] maliciousZip = BuildZipBytes(new Dictionary<string, string>
        {
            [maliciousEntry] = "bad",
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

    [Fact]
    public async Task SdkInstallService_RestoreZipUnixPermissions_RestoresNonEditorExecutableAndStripsSpecialBits()
    {
        // Pure bitmask verification runs on every OS (including Windows)
        Assert.True(SdkInstallService.TryComputeSafeUnixExecutableMode(0x8FED << 16, out UnixFileMode sanitized));
        Assert.NotEqual(UnixFileMode.None, sanitized & UnixFileMode.UserExecute);
        Assert.NotEqual(UnixFileMode.None, sanitized & UnixFileMode.GroupExecute);
        Assert.NotEqual(UnixFileMode.None, sanitized & UnixFileMode.OtherExecute);
        Assert.Equal(UnixFileMode.None, sanitized & (UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit));
        Assert.Equal(UnixFileMode.None, sanitized & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));

        Assert.True(SdkInstallService.TryComputeSafeUnixExecutableMode(0x8FFF << 16, out UnixFileMode sanitizedWorldWritable));
        Assert.Equal(UnixFileMode.None, sanitizedWorldWritable & (UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit));
        Assert.Equal(UnixFileMode.None, sanitizedWorldWritable & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));

        Assert.False(SdkInstallService.TryComputeSafeUnixExecutableMode(0x81A4 << 16, out _));

        // End-to-end extraction of a non-editor/non-packer helper executable with 0x8FED << 16 (setuid+setgid+sticky+0755)
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("bring"),
            hubStateDirOverride: tmp.CreateSubDir("state"),
            ridOverride: "linux-x64");

        string sdkDir = paths.GetSdkDir("v0.20.0");
        Directory.CreateDirectory(Path.Combine(sdkDir, "src", "BringEngine"));
        File.WriteAllText(Path.Combine(sdkDir, "src", "BringEngine", "BringEngine.csproj"), "<Project />");

        string editorExeName = BringPaths.GetExeName("BringEditor");
        byte[] editorZip = BuildZipBytesWithModes(
            new Dictionary<string, string>
            {
                [editorExeName] = "editor-stub",
                ["tools/custom-helper"] = "#!/bin/sh\necho hi\n",
            },
            new Dictionary<string, int>
            {
                [editorExeName] = 0x81ED << 16,
                ["tools/custom-helper"] = 0x8FED << 16,
            });

        using var handler = new FakeHttpHandler(new Dictionary<string, byte[]>
        {
            ["https://example.test/editor-unix.zip"] = editorZip,
        });
        using var http = new HttpClient(handler);
        var service = new SdkInstallService(paths, http);

        var release = new RemoteReleaseInfo(
            Tag: "v0.20.0",
            Version: "0.20.0",
            Name: "Unix Perms",
            PublishedAt: null,
            SdkZipUrl: null,
            EditorZipUrl: "https://example.test/editor-unix.zip",
            HtmlUrl: string.Empty,
            IsPrerelease: false);

        await service.InstallVersionAsync(release);

        string helperPath = Path.Combine(paths.GetEditorDir("v0.20.0"), "tools", "custom-helper");
        Assert.True(File.Exists(helperPath));

        if (!OperatingSystem.IsWindows())
        {
            UnixFileMode mode = File.GetUnixFileMode(helperPath);
            Assert.NotEqual(UnixFileMode.None, mode & UnixFileMode.UserExecute);
            Assert.Equal(UnixFileMode.None, mode & (UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit));
        }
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
        Assert.Throws<ArgumentException>(() => paths.GetSdkDir(".hidden"));
        Assert.Throws<ArgumentException>(() => paths.GetSdkDir("0.20..0"));
        Assert.Throws<ArgumentException>(() => paths.GetSdkDir("0.20.0 bad"));
        Assert.Throws<ArgumentException>(() => paths.GetSdkDir(""));

        Assert.EndsWith(Path.Combine("sdk", "v0.20.0"), paths.GetSdkDir("0.20.0"));
        Assert.EndsWith(
            Path.Combine("sdk", "v0.20.0", "editor", BringPaths.GetExeName("BringPacker")),
            paths.GetPackerExePath("0.20.0"));
        Assert.Equal("0 B", SdkInstallService.FormatByteSize(0));
        Assert.Equal("512 B", SdkInstallService.FormatByteSize(512));
        Assert.Equal("1.5 KB", SdkInstallService.FormatByteSize(1536));
    }

    private static byte[] BuildZipBytes(Dictionary<string, string> entries, HashSet<string>? executableEntries = null)
    {
        Dictionary<string, int>? modes = null;
        if (executableEntries != null)
        {
            modes = [];
            foreach (string key in executableEntries)
            {
                // Encode standard Unix 0100755 permissions in the upper 16 bits of ExternalAttributes
                modes[key] = 0x81ED << 16;
            }
        }

        return BuildZipBytesWithModes(entries, modes);
    }

    private static byte[] BuildZipBytesWithModes(Dictionary<string, string> entries, Dictionary<string, int>? externalAttributesByEntry)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (KeyValuePair<string, string> kv in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(kv.Key);
                if (externalAttributesByEntry != null && externalAttributesByEntry.TryGetValue(kv.Key, out int extAttr))
                {
                    entry.ExternalAttributes = extAttr;
                }

                if (!kv.Key.EndsWith('/'))
                {
                    using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                    writer.Write(kv.Value);
                }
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
