# Backstage Pass Mod Manager

Plug-and-play mods for the game, on top of BepInEx 6 (IL2CPP, be.794).
Players drop mod zips into `<game folder>\Mods\` and start the game; the manager installs, updates, disables and
removes them, and the in-game menu shows what is going on. MIT licensed (see `LICENSE`).

- **Mod format**: [docs/mod-format.md](docs/mod-format.md) (`backstage-mod.json`, content types, version ranges, updates, packing)
- **Tool menu for other mods**: [docs/mod-hub.md](docs/mod-hub.md) (the "Backstage" main-menu entry, `ModHub.Register`)
- **Writing your own mods**: [docs/modding-guide.md](docs/modding-guide.md) (decompiled references, hooking on IL2CPP, gotchas, UI, rules) and the buildable template [examples/HelloBackstage](examples/HelloBackstage)

## Screenshots

![The Mods page (F10): installed mods, update checks, settings.](docs/screenshots/mods-page.png)
*The Mods page (F10): installed mods, update checks, settings.*

![The Backstage menu on the Home Screen, one entry per installed mod.](docs/screenshots/backstage-menu.jpg)
*The Backstage menu on the Home Screen, one entry per installed mod.*

## Components

| Part | Where it is installed | What it does |
|---|---|---|
| Preloader patcher `BackstagePass.ModManager.Patcher.dll` (`src/Patcher`) | `BepInEx\patchers\BackstagePass.ModManager\` | Before plugins load: syncs `Mods\` into `BepInEx\plugins\<mod id>\` (validation, duplicates, enabled state, dependencies, content), writes the status report. Never blocks the game; skips all work when nothing changed. |
| Menu plugin `BackstagePass.ModManager.dll` (`src/Menu`, GUID `local.backstagepass.modmanager`) | `BepInEx\plugins\BackstagePass.ModManager\` | "Backstage" entry on the main menu + F10 overlay: tools, mod list with status, enable/disable, settings editor for every loaded plugin's config, install from Downloads, remove, update check/download, restart. |
| Shared core (`src/Core`) | compiled into both | Manifest parser, semver ranges, resolver, sync engine. |
| `tools\pack-mod.ps1` | - | Validates a manifest and builds `<id>-<version>.zip`. |
| `tools\pack-setup.ps1` | - | Builds `BackstagePass-Setup-<version>.zip` (installer + manager + chosen mod zips). |
| `installer\` | - | `Install.bat` / `Uninstall.bat` and their scripts (finds the game via Steam, installs BepInEx with a pinned SHA-256). |

## In-game controls

- **Main menu → Backstage**: submenu with the registered tools and **Mod Manager** (controller/keyboard/mouse, like the game's menus).
- **F10** (configurable, `[General] Hotkey` in `BepInEx\config\local.backstagepass.modmanager.cfg`): open/close the overlay anywhere.
- In the overlay: arrows / d-pad move, Enter / A select, Esc / B back, PgUp/PgDn / shoulder buttons jump, mouse works too.
- Mod list: **Enable/Disable** (code mods: applies after a restart; content-only mods: applies now), **Settings**,
  **Update** (after **Check for updates**), **Remove** (moves the zip to `Mods\.removed`), **Install mod...**
  (zips in your Downloads folder or any path), **Restart game** (asks first; Steam starts the game again).

## Building

Needs the .NET 8 SDK and a game folder with BepInEx installed and started once.

```
copy local.props.example local.props      (set GameDir)
dotnet build src\Patcher -c Release
dotnet build src\Menu -c Release
dotnet run --project tests\ModManagerTests -c Release
powershell -File tools\pack-setup.ps1 -Version 0.1.0 -Mods <mod zips>
```

Builds go to `bin\` only; nothing is copied into the game folder.

## Install / uninstall (players)

1. Close the game. 2. Unzip `BackstagePass-Setup-<version>.zip` anywhere. 3. Double-click `Install.bat`.

`Uninstall.bat` removes the manager and every file it installed from your mods; it keeps your mod zips, songs and
settings, and offers to remove BepInEx only when no other plugins are installed.
