using System.Text;
using System.Text.RegularExpressions;

namespace BringHub.Core;

public sealed record ScaffoldResult(
    string ProjectDir,
    string BprojPath,
    BringProjectManifest Manifest);

public static partial class ProjectScaffoldService
{
    public static ScaffoldResult CreateNewProject(
        string parentDir,
        string projectName,
        string engineTag,
        string sdkDir,
        string defaultWorkspace = "level")
    {
        if (string.IsNullOrWhiteSpace(parentDir))
        {
            throw new ArgumentException("Parent directory cannot be empty.", nameof(parentDir));
        }

        if (string.IsNullOrWhiteSpace(projectName))
        {
            throw new ArgumentException("Project name cannot be empty.", nameof(projectName));
        }

        string normalizedVersion = BringProjectManifest.NormalizeVersion(engineTag);
        if (string.IsNullOrWhiteSpace(normalizedVersion))
        {
            throw new ArgumentException("Engine version cannot be empty.", nameof(engineTag));
        }

        if (string.IsNullOrWhiteSpace(sdkDir))
        {
            throw new ArgumentException("SDK directory cannot be empty.", nameof(sdkDir));
        }

        string trimmedName = projectName.Trim();
        string kebabName = ToKebabCase(trimmedName);
        string pascalName = ToPascalIdentifier(trimmedName);

        string workspace = defaultWorkspace.Trim().ToLowerInvariant() switch
        {
            "vfx" => "vfx",
            "ui" => "ui",
            _ => "level",
        };

        string projectDir = BringPaths.NormalizeDirectoryPath(Path.Combine(Path.GetFullPath(parentDir), kebabName));
        if (Directory.Exists(projectDir) && Directory.EnumerateFileSystemEntries(projectDir).Any())
        {
            throw new IOException($"Target project folder already exists and is not empty: {projectDir}");
        }

        Directory.CreateDirectory(projectDir);
        Directory.CreateDirectory(Path.Combine(projectDir, "src"));
        Directory.CreateDirectory(Path.Combine(projectDir, "assets", "levels"));
        Directory.CreateDirectory(Path.Combine(projectDir, "raw_assets"));

        string bprojPath = Path.Combine(projectDir, $"{pascalName}.bproj");
        var manifest = new BringProjectManifest
        {
            SchemaVersion = BringProjectManifest.CurrentSchemaVersion,
            Name = trimmedName,
            EngineVersion = normalizedVersion,
            ProjectFile = $"src/{pascalName}.csproj",
            GameExe = $"dist/{BringPaths.GetExeName(pascalName)}",
            AssetsDir = "assets",
            RawAssetsDir = "raw_assets",
            StartupScene = "assets/levels/main.blevel.json",
            DefaultWorkspace = workspace,
        };

        BringProjectManifest.SaveAtomic(bprojPath, manifest);
        BringProjectManifest.WriteSdkPropsAtomic(projectDir, sdkDir);

        BringProjectManifest.WriteAllTextAtomic(
            Path.Combine(projectDir, ".gitignore"),
            BuildGitIgnore());

        BringProjectManifest.WriteAllTextAtomic(
            Path.Combine(projectDir, "Directory.Build.props"),
            BuildDirectoryBuildProps());

        BringProjectManifest.WriteAllTextAtomic(
            Path.Combine(projectDir, "game.json"),
            BuildGameJson(trimmedName));

        BringProjectManifest.WriteAllTextAtomic(
            Path.Combine(projectDir, "assets", "tuning.json"),
            BuildTuningJson());

        BringProjectManifest.WriteAllTextAtomic(
            Path.Combine(projectDir, "assets", "levels", "main.blevel.json"),
            BuildStarterLevelJson(trimmedName));

        BringProjectManifest.WriteAllTextAtomic(
            Path.Combine(projectDir, "raw_assets", ".gitkeep"),
            string.Empty);

        BringProjectManifest.WriteAllTextAtomic(
            Path.Combine(projectDir, "src", $"{pascalName}.csproj"),
            BuildCsproj(pascalName));

        BringProjectManifest.WriteAllTextAtomic(
            Path.Combine(projectDir, "src", "Program.cs"),
            BuildProgramCs(pascalName, trimmedName));

        BringProjectManifest.WriteAllTextAtomic(
            Path.Combine(projectDir, "README.md"),
            BuildReadme(trimmedName, pascalName, normalizedVersion));

        return new ScaffoldResult(projectDir, bprojPath, manifest);
    }

    public static string ToKebabCase(string rawName)
    {
        List<string> words = ExtractWords(rawName);
        if (words.Count == 0)
        {
            return "bring-game";
        }

        return string.Join('-', words.Select(static w => w.ToLowerInvariant()));
    }

    public static string ToPascalIdentifier(string rawName)
    {
        List<string> words = ExtractWords(rawName);
        if (words.Count == 0)
        {
            return "BringGame";
        }

        var sb = new StringBuilder();
        foreach (string word in words)
        {
            if (word.Length == 0)
            {
                continue;
            }

            sb.Append(char.ToUpperInvariant(word[0]));
            if (word.Length > 1)
            {
                sb.Append(word[1..]);
            }
        }

        string id = sb.ToString();
        if (id.Length == 0)
        {
            return "BringGame";
        }

        if (char.IsDigit(id[0]))
        {
            id = "Game" + id;
        }

        return id;
    }

    private static List<string> ExtractWords(string rawName)
    {
        List<string> words = [];
        foreach (Match match in WordRegex().Matches(rawName))
        {
            if (match.Success && !string.IsNullOrEmpty(match.Value))
            {
                words.Add(match.Value);
            }
        }

        return words;
    }

    private static string BuildGitIgnore() =>
        """
        bin/
        obj/
        dist/
        .bring-sdk.props
        .vs/
        .vscode/
        *.user
        .DS_Store
        """.Replace("\r\n", "\n") + "\n";

    private static string BuildDirectoryBuildProps() =>
        """
        <Project>
          <!-- Local SDK pointer managed by Bring Hub (gitignored) -->
          <Import Project="$(MSBuildThisFileDirectory).bring-sdk.props" Condition="Exists('$(MSBuildThisFileDirectory).bring-sdk.props')" />

          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <LangVersion>latest</LangVersion>
            <ImplicitUsings>disable</ImplicitUsings>
            <Nullable>enable</Nullable>
            <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
            <Deterministic>true</Deterministic>
            <AnalysisLevel>latest</AnalysisLevel>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            <WarningsNotAsErrors>$(WarningsNotAsErrors);NU1901;NU1902;NU1903;NU1904</WarningsNotAsErrors>
          </PropertyGroup>
        </Project>
        """.Replace("\r\n", "\n") + "\n";

    private static string BuildGameJson(string displayName)
    {
        string escapedTitle = EscapeJsonString(displayName);
        return $$"""
        {
          "window": {
            "title": "{{escapedTitle}}",
            "width": 1280,
            "height": 720,
            "fullscreen": true,
            "vsync": true
          },
          "clear_color": "#14161D",
          "ticker": {
            "max_fps": 60
          },
          "memory": {
            "engine_persistent_kb": 12288,
            "engine_frame_kb": 4096,
            "engine_scratch_kb": 8192,
            "engine_dynamic_kb": 4096,
            "game_persistent_kb": 2048,
            "game_level_kb": 4096,
            "game_frame_kb": 1024
          },
          "profiler": {
            "hud": true
          }
        }
        """.Replace("\r\n", "\n") + "\n";
    }

    private static string BuildTuningJson() =>
        """
        {
          "player_move_speed": 6.0,
          "camera_smooth_time": 0.14
        }
        """.Replace("\r\n", "\n") + "\n";

    private static string BuildStarterLevelJson(string displayName)
    {
        string sceneName = EscapeJsonString($"{displayName} - Main");
        return $$"""
        {
          "schemaVersion": 1,
          "name": "{{sceneName}}",
          "lookPresetPath": "",
          "tilemapPath": "",
          "objects": [
            {
              "name": "MainCamera",
              "parentIndex": -1,
              "kind": "Camera",
              "position": [0, 6, 10],
              "rotationEulerDeg": [-28, 0, 0],
              "scale": [1, 1, 1],
              "assetName": "",
              "secondaryAssetName": "",
              "textContent": "",
              "color": [0.08, 0.09, 0.12, 1],
              "layerMask": 1,
              "sortingLayer": 0,
              "orderInLayer": 0,
              "visible": true,
              "castShadow": false,
              "spriteSize": [1, 1],
              "spritePivot": [0.5, 0.5],
              "spriteBillboard": "None",
              "spriteBlend": "AlphaBlend",
              "spriteDrawMode": "Simple",
              "lightRadius": 8,
              "lightIntensity": 1.5,
              "cameraProjection": "Perspective",
              "cameraFovOrOrtho": 60,
              "cameraNear": 0.1,
              "cameraFar": 500,
              "cameraDepthOrder": 0,
              "textScale": 0.02,
              "textAlignH": "Center",
              "textAlignV": "Middle"
            },
            {
              "name": "KeyLight",
              "parentIndex": -1,
              "kind": "PointLight",
              "position": [4, 5, 3],
              "rotationEulerDeg": [0, 0, 0],
              "scale": [1, 1, 1],
              "assetName": "",
              "secondaryAssetName": "",
              "textContent": "",
              "color": [1, 0.92, 0.78, 1],
              "layerMask": 1,
              "sortingLayer": 0,
              "orderInLayer": 0,
              "visible": true,
              "castShadow": false,
              "spriteSize": [1, 1],
              "spritePivot": [0.5, 0.5],
              "spriteBillboard": "None",
              "spriteBlend": "AlphaBlend",
              "spriteDrawMode": "Simple",
              "lightRadius": 14,
              "lightIntensity": 2.2,
              "cameraProjection": "Perspective",
              "cameraFovOrOrtho": 60,
              "cameraNear": 0.1,
              "cameraFar": 500,
              "cameraDepthOrder": 0,
              "textScale": 0.02,
              "textAlignH": "Center",
              "textAlignV": "Middle"
            }
          ],
          "colliders": [
            {
              "name": "FloorCollider",
              "kind": "Box3D",
              "center": [0, -0.5, 0],
              "halfExtents": [10, 0.5, 10],
              "radius": 0.5,
              "layerMask": 1,
              "isTrigger": false
            }
          ],
          "markers": [
            {
              "name": "player_spawn",
              "kind": "PlayerSpawn",
              "position": [0, 0, 0],
              "rotationEulerDeg": [0, 0, 0],
              "scale": [1, 1, 1],
              "properties": []
            }
          ]
        }
        """.Replace("\r\n", "\n") + "\n";
    }

    private static string BuildCsproj(string pascalName) =>
        $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <RootNamespace>{{pascalName}}</RootNamespace>
            <AssemblyName>{{pascalName}}</AssemblyName>
            <InvariantGlobalization>true</InvariantGlobalization>
          </PropertyGroup>

          <!-- Self-contained single-file ReadyToRun desktop build when publishing for a target RID -->
          <PropertyGroup Condition="'$(RuntimeIdentifier)' != ''">
            <SelfContained>true</SelfContained>
            <PublishSingleFile>true</PublishSingleFile>
            <PublishReadyToRun>true</PublishReadyToRun>
          </PropertyGroup>

          <ItemGroup>
            <ProjectReference Include="$(BringEngineDir)\src\BringEngine\BringEngine.csproj" />
          </ItemGroup>

          <ItemGroup>
            <Content Include="..\game.json" CopyToOutputDirectory="PreserveNewest" Link="game.json" />
            <!-- Ship compressed .bpack bundles, level/UI/VFX JSON, shaders, and audio — never loose raw textures -->
            <Content Include="..\assets\**\*"
                     Exclude="..\assets\**\*.png;..\assets\**\*.jpg;..\assets\**\*.jpeg;..\assets\**\*.bmp;..\assets\**\*.tga"
                     CopyToOutputDirectory="PreserveNewest"
                     LinkBase="assets" />
          </ItemGroup>
        </Project>
        """.Replace("\r\n", "\n") + "\n";

    private static string BuildProgramCs(string pascalName, string displayName)
    {
        string escapedTitle = EscapeCSharpString(displayName);
        return $$"""
        using System;
        using BringEngine;
        using BringEngine.Core.Memory;

        namespace {{pascalName}};

        public static unsafe class Program
        {
            public static int Main()
            {
                Console.WriteLine($"{{escapedTitle}} - powered by {EngineInfo.Name} v{EngineInfo.Version}");

                NativeMemoryTracker.ResetStatsForTest();
                EngineAllocators alloc = EngineAllocators.Create(
                    persistentBytes: 4 * 1024 * 1024,
                    frameBytes: 1 * 1024 * 1024,
                    scratchBytes: 2 * 1024 * 1024,
                    dynamicBytes: 1 * 1024 * 1024);

                try
                {
                    // See $(BringEngineDir)/AGENTS.md and src/ShowcaseGame/AGENT_README.md
                    // for the full Bring Engine 2-thread Simulation/View pipeline blueprint.
                    Console.WriteLine($"Initialized native arenas (live bytes: {NativeMemoryTracker.LiveBytes}).");
                }
                finally
                {
                    alloc.Dispose();
                }

                Console.WriteLine($"Shutdown clean (native leaks: {NativeMemoryTracker.LiveBytes} bytes).");
                return NativeMemoryTracker.LiveBytes == 0 ? 0 : 1;
            }
        }
        """.Replace("\r\n", "\n") + "\n";
    }

    private static string BuildReadme(string displayName, string pascalName, string engineVersion) =>
        $$"""
        # {{displayName}}

        Built with **Bring Engine v{{engineVersion}}** and managed by **Bring Hub**.

        ## Quick Start

        ```bash
        # Build & run
        dotnet run --project src/{{pascalName}}.csproj -c Release

        # Publish self-contained ReadyToRun desktop build
        dotnet publish src/{{pascalName}}.csproj -c Release -r win-x64 -o dist
        ```

        Double-click `{{pascalName}}.bproj` to open directly in **BringEditor**.
        """.Replace("\r\n", "\n") + "\n";

    private static string EscapeJsonString(string value)
    {
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
    }

    private static string EscapeCSharpString(string value)
    {
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("{", "{{", StringComparison.Ordinal)
            .Replace("}", "}}", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"[A-Z]?[a-z]+|[A-Z]+(?![a-z])|\d+")]
    private static partial Regex WordRegex();
}
