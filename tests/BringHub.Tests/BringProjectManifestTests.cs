using System.Text;
using System.Text.Json;
using BringHub.Core;
using Xunit;

namespace BringHub.Tests;

public sealed class BringProjectManifestTests
{
    [Fact]
    public void RoundTrip_SchemaV1_ExactJsonKeys_OmitsDeprecatedDirKeys_AndNoBom()
    {
        using var tmp = new TempDirScope();
        string bprojPath = Path.Combine(tmp.Root, "StarRunner.bproj");

        var original = new BringProjectManifest
        {
            SchemaVersion = 1,
            Name = "Star Runner",
            EngineVersion = "v0.20.0",
            ProjectFile = "src/StarRunner.csproj",
            GameExe = "dist/StarRunner.exe",
            StartupScene = "assets/scenes/main.blevel.json",
            DefaultWorkspace = "level",
        };

        BringProjectManifest.SaveAtomic(bprojPath, original);

        // Verify UTF-8 without BOM
        byte[] raw = File.ReadAllBytes(bprojPath);
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);

        // Verify exact snake_case schema v1 keys (canonical v0.20.0 omits assets_dir & raw_assets_dir)
        using (JsonDocument doc = JsonDocument.Parse(raw))
        {
            JsonElement root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("schema_version").GetInt32());
            Assert.Equal("Star Runner", root.GetProperty("name").GetString());
            Assert.Equal("0.20.0", root.GetProperty("engine_version").GetString());
            Assert.Equal("src/StarRunner.csproj", root.GetProperty("project_file").GetString());
            Assert.Equal("dist/StarRunner.exe", root.GetProperty("game_exe").GetString());
            Assert.Equal("assets/scenes/main.blevel.json", root.GetProperty("startup_scene").GetString());
            Assert.Equal("level", root.GetProperty("default_workspace").GetString());
            Assert.False(root.TryGetProperty("assets_dir", out _));
            Assert.False(root.TryGetProperty("raw_assets_dir", out _));
        }

        Assert.True(BringProjectManifest.TryLoadFromFile(bprojPath, out BringProjectManifest? loaded, out string error));
        Assert.Equal(string.Empty, error);
        Assert.NotNull(loaded);
        Assert.Equal(1, loaded!.SchemaVersion);
        Assert.Equal("Star Runner", loaded.Name);
        Assert.Equal("0.20.0", loaded.EngineVersion);
        Assert.Equal("src/StarRunner.csproj", loaded.ProjectFile);
        Assert.Equal("dist/StarRunner.exe", loaded.GameExe);
        Assert.Equal("assets/scenes/main.blevel.json", loaded.StartupScene);
        Assert.Equal("level", loaded.DefaultWorkspace);

        // Ensure no leftover .tmp files
        Assert.Empty(Directory.GetFiles(tmp.Root, "*.tmp"));
    }

    [Fact]
    public void TryLoadFromFile_ToleratesLegacyDirKeysAndBom_OmitsDeadDirKeysOnSave_AndPreservesFutureFields()
    {
        using var tmp = new TempDirScope();
        string bprojPath = Path.Combine(tmp.Root, "FutureGame.bproj");

        const string json = """
        {
          "schema_version": 1,
          "name": "Future Game",
          "engine_version": "V0.19.2",
          "project_file": "src/FutureGame.csproj",
          "game_exe": "",
          "assets_dir": "assets",
          "raw_assets_dir": "raw_assets",
          "startup_scene": "assets/scenes/intro.blevel.json",
          "default_workspace": "VFX",
          "future_flag": true,
          "custom_tags": ["coop", "3d"]
        }
        """;

        File.WriteAllText(bprojPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.True(BringProjectManifest.TryLoadFromFile(bprojPath, out BringProjectManifest? loaded, out string err));
        Assert.Equal(string.Empty, err);
        Assert.NotNull(loaded);
        Assert.Equal("0.19.2", loaded!.EngineVersion);
        Assert.Equal("vfx", loaded.DefaultWorkspace);
        Assert.NotNull(loaded.ExtensionData);
        Assert.True(loaded.ExtensionData!.ContainsKey("future_flag"));
        Assert.True(loaded.ExtensionData.ContainsKey("custom_tags"));
        Assert.False(loaded.ExtensionData.ContainsKey("assets_dir"));
        Assert.False(loaded.ExtensionData.ContainsKey("raw_assets_dir"));

        // Simulate upgrading engine version & saving back: dead dir keys must NOT be written back out
        loaded.EngineVersion = "0.20.0";
        BringProjectManifest.SaveAtomic(bprojPath, loaded);

        string savedJson = File.ReadAllText(bprojPath);
        using (JsonDocument savedDoc = JsonDocument.Parse(savedJson))
        {
            JsonElement root = savedDoc.RootElement;
            Assert.Equal("0.20.0", root.GetProperty("engine_version").GetString());
            Assert.False(root.TryGetProperty("assets_dir", out _));
            Assert.False(root.TryGetProperty("raw_assets_dir", out _));
            Assert.True(root.GetProperty("future_flag").GetBoolean());
            Assert.Equal(2, root.GetProperty("custom_tags").GetArrayLength());
        }

        // Even if someone manually inserts deprecated keys into ExtensionData, SaveAtomic strips them
        loaded.ExtensionData["assets_dir"] = JsonSerializer.SerializeToElement("custom_assets");
        loaded.ExtensionData["RAW_ASSETS_DIR"] = JsonSerializer.SerializeToElement("custom_raw");
        BringProjectManifest.SaveAtomic(bprojPath, loaded);

        using (JsonDocument strippedDoc = JsonDocument.Parse(File.ReadAllText(bprojPath)))
        {
            Assert.False(strippedDoc.RootElement.TryGetProperty("assets_dir", out _));
            Assert.False(strippedDoc.RootElement.TryGetProperty("raw_assets_dir", out _));
            Assert.False(strippedDoc.RootElement.TryGetProperty("RAW_ASSETS_DIR", out _));
            Assert.True(strippedDoc.RootElement.GetProperty("future_flag").GetBoolean());
        }
    }

    [Fact]
    public void TryLoadFromFile_ValidatesEngineVersion_DefaultWorkspace_AndLegacyDirTypes()
    {
        using var tmp = new TempDirScope();

        // Reject path-traversal or invalid characters in engine_version
        string badVerPath = tmp.WriteFile("BadVer.bproj", """{"schema_version":1,"name":"Bad","engine_version":"../evil"}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(badVerPath, out _, out string badVerErr));
        Assert.Contains("engine_version", badVerErr);

        string dotVerPath = tmp.WriteFile("DotVer.bproj", """{"schema_version":1,"name":"Dot","engine_version":".0.20.0"}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(dotVerPath, out _, out _));

        // Reject invalid default_workspace (unknown, explicit null, empty, or whitespace)
        string badWsPath = tmp.WriteFile("BadWs.bproj", """{"schema_version":1,"name":"Ws","engine_version":"0.20.0","default_workspace":"audio"}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(badWsPath, out _, out string badWsErr));
        Assert.Contains("default_workspace", badWsErr);

        string nullWsPath = tmp.WriteFile("NullWs.bproj", """{"schema_version":1,"name":"Ws","engine_version":"0.20.0","default_workspace":null}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(nullWsPath, out _, out string nullWsErr));
        Assert.Contains("default_workspace", nullWsErr);

        string emptyWsPath = tmp.WriteFile("EmptyWs.bproj", """{"schema_version":1,"name":"Ws","engine_version":"0.20.0","default_workspace":""}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(emptyWsPath, out _, out string emptyWsErr));
        Assert.Contains("default_workspace", emptyWsErr);

        string spaceWsPath = tmp.WriteFile("SpaceWs.bproj", """{"schema_version":1,"name":"Ws","engine_version":"0.20.0","default_workspace":"   "}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(spaceWsPath, out _, out string spaceWsErr));
        Assert.Contains("default_workspace", spaceWsErr);

        // Omitted default_workspace defaults cleanly to "level"
        string omittedWsPath = tmp.WriteFile("OmittedWs.bproj", """{"schema_version":1,"name":"Omitted","engine_version":"0.20.0"}""");
        Assert.True(BringProjectManifest.TryLoadFromFile(omittedWsPath, out BringProjectManifest? omittedWsLoaded, out string omittedWsErr));
        Assert.Equal(string.Empty, omittedWsErr);
        Assert.Equal("level", omittedWsLoaded!.DefaultWorkspace);

        // Reject missing, null, or blank name (matches Bring Engine ProjectFileData)
        string missingNamePath = tmp.WriteFile("MissingName.bproj", """{"schema_version":1,"engine_version":"0.20.0"}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(missingNamePath, out _, out string missingNameErr));
        Assert.Contains("name", missingNameErr);

        string blankNamePath = tmp.WriteFile("BlankName.bproj", """{"schema_version":1,"name":"   ","engine_version":"0.20.0"}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(blankNamePath, out _, out string blankNameErr));
        Assert.Contains("name", blankNameErr);

        // Reject non-string legacy assets_dir & raw_assets_dir
        string badLegacyTypePath = tmp.WriteFile("BadLegacy.bproj", """{"schema_version":1,"name":"BadLegacy","engine_version":"0.20.0","assets_dir":123}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(badLegacyTypePath, out _, out _));

        string badLegacyRawTypePath = tmp.WriteFile("BadLegacyRaw.bproj", """{"schema_version":1,"name":"BadLegacyRaw","engine_version":"0.20.0","raw_assets_dir":123}""");
        Assert.False(BringProjectManifest.TryLoadFromFile(badLegacyRawTypePath, out _, out _));

        // Tolerate mixed-case and whitespace-padded legacy dir keys, and strip them on save
        string mixedLegacyPath = tmp.WriteFile(
            "MixedLegacy.bproj",
            """{"schema_version":1,"name":"MixedLegacy","engine_version":"0.20.0","ASSETS_DIR":"  assets  ","Raw_Assets_Dir":"  raw_assets  "}""");
        Assert.True(BringProjectManifest.TryLoadFromFile(mixedLegacyPath, out BringProjectManifest? mixedLoaded, out string mixedErr));
        Assert.Equal(string.Empty, mixedErr);
        Assert.NotNull(mixedLoaded);
        BringProjectManifest.SaveAtomic(mixedLegacyPath, mixedLoaded!);
        using (JsonDocument mixedDoc = JsonDocument.Parse(File.ReadAllText(mixedLegacyPath)))
        {
            Assert.False(mixedDoc.RootElement.TryGetProperty("assets_dir", out _));
            Assert.False(mixedDoc.RootElement.TryGetProperty("ASSETS_DIR", out _));
            Assert.False(mixedDoc.RootElement.TryGetProperty("raw_assets_dir", out _));
            Assert.False(mixedDoc.RootElement.TryGetProperty("Raw_Assets_Dir", out _));
        }

        // Tolerate null legacy dir keys
        string nullLegacyPath = tmp.WriteFile("NullLegacy.bproj", """{"schema_version":1,"name":"NullLegacy","engine_version":"0.20.0","assets_dir":null,"raw_assets_dir":null}""");
        Assert.True(BringProjectManifest.TryLoadFromFile(nullLegacyPath, out BringProjectManifest? nullLoaded, out string nullErr));
        Assert.Equal(string.Empty, nullErr);
        Assert.NotNull(nullLoaded);

        // SaveAtomic rejects invalid engine_version and blank name
        Assert.Throws<ArgumentException>(() =>
            BringProjectManifest.SaveAtomic(
                Path.Combine(tmp.Root, "InvalidSave.bproj"),
                new BringProjectManifest { Name = "Invalid", EngineVersion = "0.20..0" }));

        Assert.Throws<ArgumentException>(() =>
            BringProjectManifest.SaveAtomic(
                Path.Combine(tmp.Root, "BlankNameSave.bproj"),
                new BringProjectManifest { Name = "", EngineVersion = "0.20.0" }));

        Assert.Throws<ArgumentException>(() =>
            BringProjectManifest.SaveAtomic(
                Path.Combine(tmp.Root, "WhitespaceNameSave.bproj"),
                new BringProjectManifest { Name = "   ", EngineVersion = "0.20.0" }));
    }

    [Theory]
    [InlineData("v0.20.0", "0.20.0", "v0.20.0")]
    [InlineData("v0.18.0", "0.18.0", "v0.18.0")]
    [InlineData("V1.2.3", "1.2.3", "v1.2.3")]
    [InlineData("  0.17.0  ", "0.17.0", "v0.17.0")]
    [InlineData("", "", "")]
    [InlineData(null, "", "")]
    [InlineData("../evil", "../evil", "")]
    [InlineData(".hidden", ".hidden", "")]
    [InlineData("0.20.0 bad", "0.20.0 bad", "")]
    public void VersionNormalization_AndFormatting(string? raw, string expectedNorm, string expectedTag)
    {
        Assert.Equal(expectedNorm, BringProjectManifest.NormalizeVersion(raw));
        Assert.Equal(expectedTag, BringProjectManifest.FormatTag(raw));
    }

    [Fact]
    public void CompareVersionsDesc_OrdersSemVerNumerically()
    {
        string[] versions = ["v0.5.1", "v0.18.0", "v0.2.0", "v0.17.0", "v0.11.0", "v0.18.0-rc.1"];
        Array.Sort(versions, BringProjectManifest.CompareVersionsDesc);

        Assert.Equal(["v0.18.0", "v0.18.0-rc.1", "v0.17.0", "v0.11.0", "v0.5.1", "v0.2.0"], versions);
    }

    [Fact]
    public void FindInDirectory_ReturnsFirstSortedBproj()
    {
        using var tmp = new TempDirScope();
        tmp.WriteFile("Zeta.bproj", "{}");
        tmp.WriteFile("Alpha.bproj", "{}");

        string? found = BringProjectManifest.FindInDirectory(tmp.Root);
        Assert.NotNull(found);
        Assert.Equal("Alpha.bproj", Path.GetFileName(found));
    }

    [Fact]
    public void DetectLegacyProject_AndWriteSdkPropsAtomic()
    {
        using var tmp = new TempDirScope();
        string projDir = tmp.CreateSubDir("shadow-keep");

        string initialSdkDir = Path.Combine(tmp.Root, ".bring", "sdk", "v0.17.0");
        BringProjectManifest.WriteSdkPropsAtomic(projDir, initialSdkDir);

        tmp.WriteFile(
            Path.Combine("shadow-keep", "game.json"),
            """
            {
              "window": {
                "title": "Shadow Keep"
              }
            }
            """);

        tmp.WriteFile(
            Path.Combine("shadow-keep", "src", "ShadowKeep.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <AssemblyName>ShadowKeep</AssemblyName>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="$(BringEngineDir)\src\BringEngine\BringEngine.csproj" />
              </ItemGroup>
            </Project>
            """);

        tmp.WriteFile(
            Path.Combine("shadow-keep", "assets", "levels", "crypt.blevel.json"),
            """{ "schemaVersion": 1, "name": "Crypt" }""");

        Assert.True(BringProjectManifest.DetectLegacyProject(projDir, out BringProjectManifest? legacy));
        Assert.NotNull(legacy);
        Assert.Equal("Shadow Keep", legacy!.Name);
        Assert.Equal("0.17.0", legacy.EngineVersion);
        Assert.Equal("src/ShadowKeep.csproj", legacy.ProjectFile);
        Assert.Equal("assets/levels/crypt.blevel.json", legacy.StartupScene);

        // Update .bring-sdk.props to v0.20.0 and add canonical assets/scenes/main.blevel.json;
        // verify canonical assets/scenes/ is preferred over legacy assets/levels/
        string updatedSdkDir = Path.Combine(tmp.Root, ".bring", "sdk", "v0.20.0");
        BringProjectManifest.WriteSdkPropsAtomic(projDir, updatedSdkDir);
        tmp.WriteFile(
            Path.Combine("shadow-keep", "assets", "scenes", "main.blevel.json"),
            """{ "schemaVersion": 1, "name": "Main" }""");

        Assert.True(BringProjectManifest.DetectLegacyProject(projDir, out BringProjectManifest? updated));
        Assert.NotNull(updated);
        Assert.Equal("0.20.0", updated!.EngineVersion);
        Assert.Equal("assets/scenes/main.blevel.json", updated.StartupScene);
    }

    [Fact]
    public void DetectGameExe_RespectsExplicitPath_SkipsForeignOsAndEngineTools_AndSupportsBinPublishFallback()
    {
        using var tmp = new TempDirScope();
        string projDir = tmp.CreateSubDir("arena-game");

        // Create tool/test binaries that must be ignored
        tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "BringEditor"));
        tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "BringPacker"));
        tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "ArenaSimTests"));
        string expectedDistExe = tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "ArenaGame"));

        // Foreign-OS / non-runnable file configured in game_exe must be skipped cleanly in favor of dist fallback
        string nonRunnablePath = tmp.WriteFile(
            Path.Combine("arena-game", "dist", OperatingSystem.IsWindows() ? "ArenaGame" : "ArenaGame.exe"),
            "not-runnable-on-current-os");

        var manifestForeignExplicit = new BringProjectManifest
        {
            Name = "Arena Game",
            ProjectFile = "src/ArenaGame.csproj",
            GameExe = Path.GetRelativePath(projDir, nonRunnablePath).Replace('\\', '/'),
        };

        string? detectedFallback = BringProjectManifest.DetectGameExe(projDir, manifestForeignExplicit);
        Assert.Equal(Path.GetFullPath(expectedDistExe), detectedFallback);

        // Now set explicit runnable game_exe pointing to a different binary
        string explicitExe = tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "custom", "ArenaCustom"));
        var manifestExplicit = new BringProjectManifest
        {
            Name = "Arena Game",
            GameExe = Path.GetRelativePath(projDir, explicitExe).Replace('\\', '/'),
        };

        string? detectedExplicit = BringProjectManifest.DetectGameExe(projDir, manifestExplicit);
        Assert.Equal(Path.GetFullPath(explicitExe), detectedExplicit);

        // Verify bin/Release/net10.0/<rid>/publish fallback when dist/ does not exist
        string publishProjDir = tmp.CreateSubDir("publish-only");
        string rid = BringPaths.GetCurrentRid();
        string publishedExe = tmp.CreateFakeExecutable(
            Path.Combine("publish-only", "bin", "Release", "net10.0", rid, "publish", "PublishOnly"));
        var publishManifest = new BringProjectManifest
        {
            Name = "Publish Only",
            GameExe = string.Empty,
        };
        Assert.Equal(Path.GetFullPath(publishedExe), BringProjectManifest.DetectGameExe(publishProjDir, publishManifest));

        // Verify src/bin/Release/net10.0/<rid>/publish fallback via detected src/<Game>.csproj
        string srcPublishProjDir = tmp.CreateSubDir("src-publish-only");
        tmp.WriteFile(Path.Combine("src-publish-only", "src", "SrcPublish.csproj"), "<Project />");
        string srcPublishedExe = tmp.CreateFakeExecutable(
            Path.Combine("src-publish-only", "src", "bin", "Release", "net10.0", rid, "publish", "SrcPublish"));
        var srcPublishManifest = new BringProjectManifest
        {
            Name = "Src Publish",
            ProjectFile = "src/SrcPublish.csproj",
            GameExe = string.Empty,
        };
        Assert.Equal(Path.GetFullPath(srcPublishedExe), BringProjectManifest.DetectGameExe(srcPublishProjDir, srcPublishManifest));
    }

    [Fact]
    public void DetectGameExe_SkipsForeignOsRidSubdirectories()
    {
        using var tmp = new TempDirScope();
        string projDir = tmp.CreateSubDir("cross-os-game");

        // Place fake runnable binaries inside every foreign-OS RID directory (both exact and suffixed names)
        if (OperatingSystem.IsWindows())
        {
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "linux-x64", "CrossOsGame"));
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "osx-arm64", "CrossOsGame"));
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "game-linux-x64", "CrossOsGame"));
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "game-osx-arm64", "CrossOsGame"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "win-x64", "CrossOsGame"));
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "linux-x64", "CrossOsGame"));
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "game-linux-x64", "CrossOsGame"));
        }
        else
        {
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "win-x64", "CrossOsGame"));
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "osx-arm64", "CrossOsGame"));
            tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", "game-osx-arm64", "CrossOsGame"));
        }

        var manifest = new BringProjectManifest
        {
            Name = "Cross Os Game",
            GameExe = string.Empty,
        };

        // Must NOT pick any binary from foreign-OS RID folders
        Assert.Null(BringProjectManifest.DetectGameExe(projDir, manifest));

        // Adding a current-OS RID binary must be detected cleanly
        string currentRid = BringPaths.GetCurrentRid();
        string currentExe = tmp.CreateFakeExecutable(Path.Combine("cross-os-game", "dist", currentRid, "CrossOsGame"));
        Assert.Equal(Path.GetFullPath(currentExe), BringProjectManifest.DetectGameExe(projDir, manifest));
    }

    [Fact]
    public void TryResolveProjectPath_NormalizesBackslashesAndRejectsNulBytes()
    {
        using var tmp = new TempDirScope();
        Assert.True(BringProjectManifest.TryResolveProjectPath(
            tmp.Root,
            @"assets\scenes\main.blevel.json",
            out string resolved));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(tmp.Root, "assets", "scenes", "main.blevel.json")),
            resolved);

        Assert.False(BringProjectManifest.TryResolveProjectPath(tmp.Root, "assets/scenes/\0bad.json", out string nulPath));
        Assert.Equal(string.Empty, nulPath);

        Assert.False(BringProjectManifest.TryResolveProjectPath(tmp.Root + "\0bad", "assets/scenes/main.blevel.json", out string nulRoot));
        Assert.Equal(string.Empty, nulRoot);
    }

    [Fact]
    public void TryDetectGameCsproj_ScansExplicitSrcNestedAndRoot_SkippingEngineAndToolProjects()
    {
        using var tmp = new TempDirScope();
        string projDir = tmp.CreateSubDir("nested-game");

        tmp.WriteFile(Path.Combine("nested-game", "src", "BringEngine", "BringEngine.csproj"), "<Project />");
        tmp.WriteFile(Path.Combine("nested-game", "src", "BringEditor", "BringEditor.csproj"), "<Project />");
        tmp.WriteFile(Path.Combine("nested-game", "src", "SimTests", "SimTests.csproj"), "<Project />");
        string gameProj = tmp.WriteFile(Path.Combine("nested-game", "src", "MyGame", "MyGame.csproj"), "<Project />");

        var manifest = new BringProjectManifest { Name = "My Game" };
        Assert.True(BringProjectManifest.TryDetectGameCsproj(projDir, manifest, out string detected));
        Assert.Equal(Path.GetFullPath(gameProj), detected);
    }
}
