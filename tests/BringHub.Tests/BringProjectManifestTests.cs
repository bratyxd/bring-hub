using System.Text;
using System.Text.Json;
using BringHub.Core;
using Xunit;

namespace BringHub.Tests;

public sealed class BringProjectManifestTests
{
    [Fact]
    public void RoundTrip_SchemaV1_ExactJsonKeys_AndNoBom()
    {
        using var tmp = new TempDirScope();
        string bprojPath = Path.Combine(tmp.Root, "StarRunner.bproj");

        var original = new BringProjectManifest
        {
            SchemaVersion = 1,
            Name = "Star Runner",
            EngineVersion = "v0.18.0",
            ProjectFile = "src/StarRunner.csproj",
            GameExe = "dist/StarRunner.exe",
            AssetsDir = "assets",
            RawAssetsDir = "raw_assets",
            StartupScene = "assets/levels/main.blevel.json",
            DefaultWorkspace = "level",
        };

        BringProjectManifest.SaveAtomic(bprojPath, original);

        // Verify UTF-8 without BOM
        byte[] raw = File.ReadAllBytes(bprojPath);
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);

        // Verify exact snake_case schema v1 keys
        using (JsonDocument doc = JsonDocument.Parse(raw))
        {
            JsonElement root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("schema_version").GetInt32());
            Assert.Equal("Star Runner", root.GetProperty("name").GetString());
            Assert.Equal("0.18.0", root.GetProperty("engine_version").GetString());
            Assert.Equal("src/StarRunner.csproj", root.GetProperty("project_file").GetString());
            Assert.Equal("dist/StarRunner.exe", root.GetProperty("game_exe").GetString());
            Assert.Equal("assets", root.GetProperty("assets_dir").GetString());
            Assert.Equal("raw_assets", root.GetProperty("raw_assets_dir").GetString());
            Assert.Equal("assets/levels/main.blevel.json", root.GetProperty("startup_scene").GetString());
            Assert.Equal("level", root.GetProperty("default_workspace").GetString());
        }

        Assert.True(BringProjectManifest.TryLoadFromFile(bprojPath, out BringProjectManifest? loaded, out string error));
        Assert.Equal(string.Empty, error);
        Assert.NotNull(loaded);
        Assert.Equal(1, loaded!.SchemaVersion);
        Assert.Equal("Star Runner", loaded.Name);
        Assert.Equal("0.18.0", loaded.EngineVersion);
        Assert.Equal("src/StarRunner.csproj", loaded.ProjectFile);
        Assert.Equal("dist/StarRunner.exe", loaded.GameExe);
        Assert.Equal("assets", loaded.AssetsDir);
        Assert.Equal("raw_assets", loaded.RawAssetsDir);
        Assert.Equal("assets/levels/main.blevel.json", loaded.StartupScene);
        Assert.Equal("level", loaded.DefaultWorkspace);

        // Ensure no leftover .tmp files
        Assert.Empty(Directory.GetFiles(tmp.Root, "*.tmp"));
    }

    [Fact]
    public void TryLoadFromFile_ToleratesUtf8Bom_AndPreservesUnknownFutureFields()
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
          "startup_scene": "assets/levels/intro.blevel.json",
          "default_workspace": "vfx",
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

        // Save back and verify unknown fields survived round-trip
        BringProjectManifest.SaveAtomic(bprojPath, loaded);
        string savedJson = File.ReadAllText(bprojPath);
        Assert.Contains("\"future_flag\"", savedJson);
        Assert.Contains("\"custom_tags\"", savedJson);
    }

    [Theory]
    [InlineData("v0.18.0", "0.18.0", "v0.18.0")]
    [InlineData("V1.2.3", "1.2.3", "v1.2.3")]
    [InlineData("  0.17.0  ", "0.17.0", "v0.17.0")]
    [InlineData("", "", "")]
    [InlineData(null, "", "")]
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

        // Update .bring-sdk.props to v0.18.0 and verify detection reads new version
        string updatedSdkDir = Path.Combine(tmp.Root, ".bring", "sdk", "v0.18.0");
        BringProjectManifest.WriteSdkPropsAtomic(projDir, updatedSdkDir);

        Assert.True(BringProjectManifest.DetectLegacyProject(projDir, out BringProjectManifest? updated));
        Assert.NotNull(updated);
        Assert.Equal("0.18.0", updated!.EngineVersion);
    }

    [Fact]
    public void DetectGameExe_RespectsExplicitPath_AndSkipsEngineToolsInDistFallback()
    {
        using var tmp = new TempDirScope();
        string projDir = tmp.CreateSubDir("arena-game");

        // Create tool/test binaries that must be ignored
        tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "BringEditor"));
        tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "BringPacker"));
        tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "ArenaSimTests"));
        string expectedDistExe = tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "ArenaGame"));

        var manifestNoExplicit = new BringProjectManifest
        {
            Name = "Arena Game",
            ProjectFile = "src/ArenaGame.csproj",
            GameExe = string.Empty,
        };

        string? detectedFallback = BringProjectManifest.DetectGameExe(projDir, manifestNoExplicit);
        Assert.Equal(Path.GetFullPath(expectedDistExe), detectedFallback);

        // Now set explicit game_exe pointing to a different binary
        string explicitExe = tmp.CreateFakeExecutable(Path.Combine("arena-game", "dist", "custom", "ArenaCustom"));
        var manifestExplicit = new BringProjectManifest
        {
            Name = "Arena Game",
            GameExe = Path.GetRelativePath(projDir, explicitExe).Replace('\\', '/'),
        };

        string? detectedExplicit = BringProjectManifest.DetectGameExe(projDir, manifestExplicit);
        Assert.Equal(Path.GetFullPath(explicitExe), detectedExplicit);
    }
}
