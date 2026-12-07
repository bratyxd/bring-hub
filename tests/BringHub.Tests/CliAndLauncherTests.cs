using System.Diagnostics;
using BringHub.Core;
using Xunit;

namespace BringHub.Tests;

public sealed class CliAndLauncherTests
{
    [Fact]
    public void CliDispatcher_ParsesAllFlagsAndFastPathModes()
    {
        Assert.Equal(CliCommandKind.OpenHub, CliDispatcher.Parse([]).Kind);

        CliParseResult fast = CliDispatcher.Parse(["C:\\games\\demo\\Demo.bproj"]);
        Assert.Equal(CliCommandKind.FastLaunchProject, fast.Kind);
        Assert.Equal("C:\\games\\demo\\Demo.bproj", fast.TargetPath);
        Assert.False(fast.ForceHub);

        CliParseResult forcedHub = CliDispatcher.Parse(["--hub", "C:\\games\\demo\\Demo.bproj"]);
        Assert.Equal(CliCommandKind.OpenHub, forcedHub.Kind);
        Assert.Equal("C:\\games\\demo\\Demo.bproj", forcedHub.TargetPath);
        Assert.True(forcedHub.ForceHub);

        Assert.Equal(CliCommandKind.RegisterBproj, CliDispatcher.Parse(["--register-bproj"]).Kind);
        Assert.Equal(CliCommandKind.ShowVersion, CliDispatcher.Parse(["--version"]).Kind);
        Assert.Equal(CliCommandKind.ShowHelp, CliDispatcher.Parse(["--help"]).Kind);
        Assert.Equal(CliCommandKind.Error, CliDispatcher.Parse(["--unknown-flag"]).Kind);
    }

    [Fact]
    public void TryFastLaunch_SucceedsWhenEditorInstalled_AndUpdatesRecentTimestamp()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("bring"),
            hubStateDirOverride: tmp.CreateSubDir("state"));

        // Install fake SDK + BringEditor v0.20.0 (with sibling BringPacker)
        string sdkDir = paths.GetSdkDir("v0.20.0");
        Directory.CreateDirectory(Path.Combine(sdkDir, "src", "BringEngine"));
        File.WriteAllText(Path.Combine(sdkDir, "src", "BringEngine", "BringEngine.csproj"), "<Project />");
        Directory.CreateDirectory(paths.GetEditorDir("v0.20.0"));
        File.WriteAllText(paths.GetEditorExePath("v0.20.0"), "stub");
        File.WriteAllText(paths.GetPackerExePath("v0.20.0"), "stub");

        string projDir = tmp.CreateSubDir("my-game");
        string bprojPath = Path.Combine(projDir, "MyGame.bproj");
        BringProjectManifest.SaveAtomic(bprojPath, new BringProjectManifest
        {
            Name = "My Game",
            EngineVersion = "0.20.0",
            StartupScene = "assets/scenes/main.blevel.json",
        });

        ProcessStartInfo? capturedPsi = null;
        var launcher = new EditorLauncherService(paths, psi =>
        {
            capturedPsi = psi;
            return true;
        });
        var stateStore = new HubStateStore(paths);

        bool fastLaunched = CliDispatcher.TryFastLaunch(bprojPath, stateStore, launcher, out LaunchResult result);

        Assert.True(fastLaunched);
        Assert.Equal(LaunchOutcome.Launched, result.Outcome);
        Assert.NotNull(capturedPsi);
        Assert.Equal(paths.GetEditorExePath("v0.20.0"), capturedPsi!.FileName);
        Assert.False(capturedPsi.UseShellExecute);
        Assert.True(capturedPsi.CreateNoWindow);
        Assert.Single(capturedPsi.ArgumentList);
        Assert.Equal(Path.GetFullPath(bprojPath), capturedPsi.ArgumentList[0]);

        // HubState should have recorded the project and LastOpenedUtc
        HubState state = stateStore.Load();
        HubProjectEntry entry = Assert.Single(state.Projects);
        Assert.Equal("My Game", entry.Name);
        Assert.NotNull(entry.LastOpenedUtc);
    }

    [Fact]
    public void TryFastLaunch_ReportsMissingSdk_AndMissingEditorAccurately()
    {
        using var tmp = new TempDirScope();
        var paths = new BringPaths(
            bringHomeOverride: tmp.CreateSubDir("bring"),
            hubStateDirOverride: tmp.CreateSubDir("state"));

        string projDir = tmp.CreateSubDir("missing-ver-game");
        string bprojPath = Path.Combine(projDir, "MissingVer.bproj");
        BringProjectManifest.SaveAtomic(bprojPath, new BringProjectManifest
        {
            Name = "Missing Ver",
            EngineVersion = "0.25.0",
        });

        var launcher = new EditorLauncherService(paths, static _ => true);
        var stateStore = new HubStateStore(paths);

        // Neither SDK nor Editor installed -> MissingSdk
        Assert.False(CliDispatcher.TryFastLaunch(bprojPath, stateStore, launcher, out LaunchResult missingSdk));
        Assert.Equal(LaunchOutcome.MissingSdk, missingSdk.Outcome);
        Assert.Equal("v0.25.0", missingSdk.RequiredTag);

        // Now add SDK without Editor -> MissingEditor
        string sdkDir = paths.GetSdkDir("v0.25.0");
        Directory.CreateDirectory(Path.Combine(sdkDir, "src", "BringEngine"));
        File.WriteAllText(Path.Combine(sdkDir, "src", "BringEngine", "BringEngine.csproj"), "<Project />");

        Assert.False(CliDispatcher.TryFastLaunch(bprojPath, stateStore, launcher, out LaunchResult missingEditor));
        Assert.Equal(LaunchOutcome.MissingEditor, missingEditor.Outcome);
        Assert.Equal("v0.25.0", missingEditor.RequiredTag);

        // Invalid override tag returns LaunchOutcome.Error (not MissingSdk)
        LaunchResult invalidOverride = launcher.LaunchEditorForProject(bprojPath, overrideTag: "../evil", out string invalidErr);
        Assert.Equal(LaunchOutcome.Error, invalidOverride.Outcome);
        Assert.Contains("Invalid engine_version", invalidErr);
    }

    [Fact]
    public void BuildEditorArguments_UsesFlagFallbackForLegacyAndPre018Versions()
    {
        using var tmp = new TempDirScope();
        string projDir = tmp.CreateSubDir("legacy-proj");
        string scenePath = tmp.WriteFile(Path.Combine("legacy-proj", "assets", "scenes", "arena.blevel.json"), "{}");
        string exePath = tmp.CreateFakeExecutable(Path.Combine("legacy-proj", "dist", "LegacyProj"));

        var manifest = new BringProjectManifest
        {
            Name = "Legacy Proj",
            EngineVersion = "0.17.0",
            StartupScene = "assets/scenes/arena.blevel.json",
            DefaultWorkspace = "vfx",
        };

        List<string> args = EditorLauncherService.BuildEditorArguments(projDir, bprojPath: null, manifest, "v0.17.0");
        Assert.Contains("--project", args);
        Assert.Contains(BringPaths.NormalizeDirectoryPath(projDir), args);
        Assert.Contains("--workspace", args);
        Assert.Contains("vfx", args);
        Assert.Contains("--open", args);
        Assert.Contains(Path.GetFullPath(scenePath), args);
        Assert.Contains("--game-exe", args);
        Assert.Contains(Path.GetFullPath(exePath), args);
    }
}
