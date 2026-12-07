# Bring Hub

**Bring Hub** is the standalone, cross-platform desktop project launcher and SDK manager for **[Bring Engine](https://github.com/bratyxd/bring-engine)**, built with **.NET 10** and **Avalonia 11** (`win-x64`, `linux-x64`, `osx-arm64`).

Zero dependency on `BringEngine.csproj` — ships as a compact, self-contained single-file ReadyToRun desktop binary.

---

## Features

- **Fast-Path `.bproj` Double-Click Launch**
  - Double-click any `.bproj` project file to immediately spawn the matching version of `BringEditor` from `~/.bring/sdk/<tag>/editor/` **without even starting the Hub GUI**.
  - If the required Bring Engine version or `BringEditor` binary is not installed yet, Bring Hub automatically opens with a one-click **Download & Open** prompt (or **Open with `<installed>`** fallback).
- **Multi-Version Bring Engine SDK & Editor Manager**
  - Lists locally installed SDKs under `~/.bring/sdk/v*` with `SDK ✓` / `Editor ✓` / `Packer ✓` status badges and disk sizes.
  - Fetches releases from `bratyxd/bring-engine` (GitHub Releases API) and installs `bring-sdk-<tag>.zip` + prebuilt `bring-editor-<tag>-<rid>.zip` (including the bundled sibling `BringPacker` binary with executable permissions preserved on Linux/macOS).
  - Automatic fallback for older tags without prebuilt editor zips (`dotnet publish tools/BringEditor/BringEditor.csproj -p:BringEditorGui=true` + sibling `BringPacker`).
- **Project Management & Legacy Bring Game Detection**
  - Create new buildable Bring Engine projects (`+ New Project`) using the canonical 3-folder layout (`raw_assets/common/pack.json`, `assets/{scenes,looks,vfx,ui,shaders,audio}/`, top-level `bundles/`), complete with `<PascalName>.bproj`, `.bring-sdk.props`, `Directory.Build.props`, `game.json`, starter `assets/scenes/main.blevel.json` + `assets/looks/default.look.json`, and forward-slash `src/<PascalName>.csproj` shipping `../assets/**/*` and `../bundles/**/*.bpack`.
  - Discover both modern `.bproj` projects and older legacy Bring Engine games (`.bring-sdk.props` / `game.json` / `src/*.csproj`) via **Scan Folder**, with one-click **Create `.bproj`**.
  - Switch a project's engine version from a dropdown — atomically updates both `.bproj` and `.bring-sdk.props` (cleanly dropping deprecated v1 `assets_dir`/`raw_assets_dir` keys on save).
  - One-click **Open Editor**, **Play** (auto-detects cross-OS game binaries under `dist/`, `dist/<rid>/`, and `bin/Release/net10.0/<rid>/publish/`), **Folder**, favorites, and search filtering.
- **Zero-Admin OS Integration**
  - **Windows**: Registers `.bproj` double-click strictly under `HKCU\Software\Classes` (no UAC/admin needed), installs to `~/.bring/hub/BringHub.exe`, and creates a Start Menu shortcut.
  - **Linux**: Writes `~/.local/share/applications/bring-hub.desktop` + XDG MIME package `~/.local/share/mime/packages/bring-bproj.xml`.

---

## `.bproj` Schema (Version 1)

```json
{
  "schema_version": 1,
  "name": "Star Runner",
  "engine_version": "0.20.0",
  "project_file": "src/StarRunner.csproj",
  "game_exe": "dist/StarRunner.exe",
  "startup_scene": "assets/scenes/main.blevel.json",
  "default_workspace": "level"
}
```

> **Canonical 3-Folder Layout (`v0.20.0+`)**: Bring Engine and `BringEditor` always use `raw_assets/`, `assets/`, and top-level `bundles/`. Legacy v1 `"assets_dir"` and `"raw_assets_dir"` keys are tolerated on read for backwards compatibility and omitted on save.

---

## CLI Usage

```bash
# Open Bring Hub GUI
BringHub

# Fast-launch BringEditor for a project (.bproj or directory)
BringHub path/to/MyGame.bproj

# Force open Bring Hub GUI even when passing a project path
BringHub --hub path/to/MyGame.bproj

# Register .bproj double-click association headlessly (exit 0 on success)
BringHub --register-bproj

# Version & help
BringHub --version
BringHub --help
```

---

## Build, Test & Publish

Requires the **.NET 10 SDK**.

```bash
# Build solution (Release, warnings as errors)
dotnet build BringHub.sln -c Release

# Run xUnit test suite
dotnet test BringHub.sln -c Release

# Run interactively
dotnet run --project src/BringHub/BringHub.csproj -c Release

# Self-contained single-file ReadyToRun desktop publish
dotnet publish src/BringHub/BringHub.csproj -c Release -r win-x64   -o dist/win-x64
dotnet publish src/BringHub/BringHub.csproj -c Release -r linux-x64 -o dist/linux-x64
dotnet publish src/BringHub/BringHub.csproj -c Release -r osx-arm64 -o dist/osx-arm64
```

## License

MIT — see [LICENSE](LICENSE).
