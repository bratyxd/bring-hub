using BringHub.Core;
using Xunit;

namespace BringHub.Tests;

public sealed class HubStateStoreTests
{
    [Fact]
    public void SaveAndLoad_PersistsProjectsAndSettingsAtomically()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("home"),
            hubStateDirOverride: tmp.CreateSubDir("state"),
            defaultProjectsDirOverride: tmp.CreateSubDir("projects"));

        var store = new HubStateStore(paths);
        HubState state = store.Load();
        Assert.Empty(state.Projects);
        Assert.Equal(HubState.DefaultEngineRepo, state.EngineRepo);

        string projDir = tmp.CreateSubDir("projects", "nebula");
        var manifest = new BringProjectManifest
        {
            Name = "Nebula Drift",
            EngineVersion = "0.18.0",
        };

        HubProjectEntry entry = HubStateStore.UpsertProject(
            state,
            projDir,
            manifest,
            Path.Combine(projDir, "NebulaDrift.bproj"),
            touchLastOpened: true);
        entry.Favorite = true;
        state.EngineRepo = "bratyxd/bring-engine";
        store.Save(state);

        HubState reloaded = store.Load();
        Assert.Single(reloaded.Projects);
        Assert.Equal("Nebula Drift", reloaded.Projects[0].Name);
        Assert.Equal("0.18.0", reloaded.Projects[0].EngineVersion);
        Assert.True(reloaded.Projects[0].Favorite);
        Assert.NotNull(reloaded.Projects[0].LastOpenedUtc);

        // Updating preserves Favorite flag
        manifest.EngineVersion = "0.19.0";
        HubStateStore.UpsertProject(reloaded, projDir, manifest, reloaded.Projects[0].BprojPath, touchLastOpened: false);
        Assert.Single(reloaded.Projects);
        Assert.True(reloaded.Projects[0].Favorite);
        Assert.Equal("0.19.0", reloaded.Projects[0].EngineVersion);

        Assert.True(HubStateStore.RemoveProject(reloaded, projDir));
        Assert.Empty(reloaded.Projects);
    }

    [Fact]
    public void Load_RecoversGracefullyFromCorruptStateFile()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("home"),
            hubStateDirOverride: tmp.CreateSubDir("state"));

        File.WriteAllText(paths.HubStateFilePath, "{ broken json");
        var store = new HubStateStore(paths);
        HubState state = store.Load();

        Assert.NotNull(state);
        Assert.Empty(state.Projects);
        Assert.Equal(HubState.DefaultEngineRepo, state.EngineRepo);
    }

    [Fact]
    public void ScanFolderForProjects_DiscoversBprojAndLegacyGames()
    {
        using var tmp = new TempDirScope();
        string workspace = tmp.CreateSubDir("games");

        // 1. Modern .bproj game
        string modernDir = tmp.CreateSubDir("games", "nova-quest");
        BringProjectManifest.SaveAtomic(
            Path.Combine(modernDir, "NovaQuest.bproj"),
            new BringProjectManifest
            {
                Name = "Nova Quest",
                EngineVersion = "0.18.0",
            });

        // 2. Legacy Bring game (.bring-sdk.props + game.json + src/*.csproj)
        string legacyDir = tmp.CreateSubDir("games", "retro-rally");
        BringProjectManifest.WriteSdkPropsAtomic(legacyDir, Path.Combine(tmp.Root, ".bring", "sdk", "v0.17.0"));
        tmp.WriteFile(Path.Combine("games", "retro-rally", "game.json"), """{"window":{"title":"Retro Rally"}}""");
        tmp.WriteFile(
            Path.Combine("games", "retro-rally", "src", "RetroRally.csproj"),
            """<Project><ItemGroup><ProjectReference Include="$(BringEngineDir)\src\BringEngine\BringEngine.csproj" /></ItemGroup></Project>""");

        // 3. Ignored folders under bin/ and bundles/
        string ignoredBin = tmp.CreateSubDir("games", "bin", "fake-proj");
        BringProjectManifest.SaveAtomic(
            Path.Combine(ignoredBin, "Ignored.bproj"),
            new BringProjectManifest { Name = "ShouldNotAppear", EngineVersion = "0.20.0" });

        string ignoredBundles = tmp.CreateSubDir("games", "bundles", "fake-bundle");
        BringProjectManifest.SaveAtomic(
            Path.Combine(ignoredBundles, "IgnoredBundle.bproj"),
            new BringProjectManifest { Name = "ShouldNotAppearEither", EngineVersion = "0.20.0" });

        // 4. Unrelated random folder
        tmp.WriteFile(Path.Combine("games", "notes", "readme.txt"), "not a game");

        List<DiscoveredProject> discovered = HubStateStore.ScanFolderForProjects(workspace, maxDepth: 3);
        Assert.Equal(2, discovered.Count);

        DiscoveredProject modern = Assert.Single(discovered, static p => !p.IsLegacy);
        Assert.Equal("Nova Quest", modern.Manifest.Name);
        Assert.Equal("0.18.0", modern.Manifest.EngineVersion);
        Assert.NotNull(modern.BprojPath);

        DiscoveredProject legacy = Assert.Single(discovered, static p => p.IsLegacy);
        Assert.Equal("Retro Rally", legacy.Manifest.Name);
        Assert.Equal("0.17.0", legacy.Manifest.EngineVersion);
        Assert.Null(legacy.BprojPath);
    }
}
