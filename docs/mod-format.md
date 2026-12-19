# Backstage Pass mod format (format 1)

A **mod** is a `.zip` file (or an unzipped folder) with a `backstage-mod.json` manifest at its root.
Players drop mods into `<game folder>\Mods\` and start the game; the mod manager installs, updates
and removes them. Mod authors build the zip with `tools\pack-mod.ps1` (see [Packing a mod](#packing-a-mod)).

```
my-mod-1.0.0.zip
├── backstage-mod.json
├── plugins/
│   └── MyMod.dll
└── songs/                      (optional content)
    └── Some Artist - Some Song/
        ├── song.ini
        ├── notes.chart
        └── song.ogg
```

The manifest may also sit inside a single top-level folder of the zip (`MyMod/backstage-mod.json`);
that folder is then treated as the root. People often zip the folder itself, so both work.

## backstage-mod.json

```json
{
  "format": 1,
  "id": "backstagepass.songloader",
  "name": "Backstage Pass",
  "version": "0.3.0",
  "author": "Codewow",
  "description": "Play your own Clone Hero-format songs in the game.",
  "website": "https://github.com/owner/repo",
  "updates": { "github": "owner/repo" },
  "dependencies": { "backstagepass.modmanager": ">=0.1.0" },
  "incompatible": [],
  "plugins": ["plugins/BackstagePass.dll"],
  "content": { "songs": "songs/" }
}
```

`//` and `/* */` comments and trailing commas are allowed. Unknown fields produce a warning and are ignored.

| Field | Required | Meaning |
|---|---|---|
| `format` | yes | Always `1` for now. A manifest with a higher format is refused with "needs a newer mod manager". |
| `id` | yes | Unique id, lowercase: letters, digits and `.` `-` `_`, segments separated by dots, at most 64 characters. Use a reverse-DNS-ish name (`yourname.coolmod`). The id is also the install folder (`BepInEx\plugins\<id>\`). `backstagepass.modmanager` is reserved. **Never change it between versions.** |
| `name` | yes | Display name. |
| `version` | yes | [Semantic version](https://semver.org) `MAJOR.MINOR.PATCH` with optional `-prerelease` / `+build` (e.g. `1.2.0`, `2.0.0-beta.1`). |
| `author`, `description` | no | Shown in the in-game menu. |
| `website` | no | `http(s)` URL. |
| `updates.github` | no | `"owner/repo"`. Enables "Check for updates" (see [Updates](#updates)). |
| `dependencies` | no | Object of `"mod id": "version range"`. Use `backstagepass.modmanager` to require a manager version. |
| `incompatible` | no | Mod ids this mod must not be installed together with. If one of them is active, **this** mod is held back. |
| `plugins` | no | BepInEx plugin files in the zip. A file entry (`"plugins/MyMod.dll"`) is installed by its file name; a folder entry ending in `/` (`"plugins/"`) is installed with everything below it, keeping sub-folders. |
| `content` | no | No-code content, `"type": "folder in the zip"`. See [Content types](#content-types). |

A mod needs at least one of `plugins` / `content` (otherwise it is valid but does nothing, and you get a warning).
Paths are relative, use `/`, and may not contain `..` or drive letters.

### Version ranges

npm-style:

| Range | Matches |
|---|---|
| `1.2.3`, `=1.2.3` | exactly 1.2.3 |
| `>=1.2.0`, `>1.2.0`, `<2.0.0`, `<=2.0.0` | comparisons |
| `>=1.2.0 <2.0.0` | both (space = AND) |
| `^1.2.3` | `>=1.2.3 <2.0.0` (`^0.2.3` = `>=0.2.3 <0.3.0`, `^0.0.3` = `>=0.0.3 <0.0.4`) |
| `~1.2.3` | `>=1.2.3 <1.3.0` |
| `1.x`, `1.2`, `1` | partial versions (`1.2` = `>=1.2.0 <1.3.0`) |
| `1.0.0 - 2.0.0` | inclusive hyphen range |
| `^1.0.0 \|\| ^2.0.0` | either |
| `*` or `""` | any version |

Prerelease versions are compared by plain semver precedence (`1.0.0-beta < 1.0.0`).

### Content types

| Type | What the manager does |
|---|---|
| `songs` | Copies the folder to `<game>\Mods\.content\<id>\songs\` and adds that path to the song loader's `[General] ExtraSongFolders` setting (`BepInEx\config\local.backstagepass.cfg`, semicolon-separated). The player's own entries in that setting are kept; only the manager's entries are ever removed. Songs are folders with `song.ini` (+ `notes.chart`/`notes.mid` + audio), any depth. |
| `config` | Every `*.cfg` file in the folder is merged into the same-named file in `BepInEx\config\`, **only for keys the player hasn't set**: a key is written when it is missing, or still equals the plugin's documented `# Default value:`. Each key is considered once per mod, so a player who later changes it back keeps their choice. Config values are not removed when the mod is removed. |

Other types (planned: textures, asset bundles) are accepted with a warning and ignored by this version,
so a mod can ship them early without breaking older managers.

Content-only mods (no `plugins`) can be enabled, disabled, installed and removed **while the game runs**;
the manager asks the song loader to rescan (if the loader offers `BackstagePass.Game.CustomSongs.RequestRescan()`),
otherwise the change shows on the next start.

### Plain BepInEx plugins

A loose `.dll` dropped into `Mods\` is treated as a mod with `id` = the file name without `.dll`,
the version from the dll's file/product version (or 0.0.0), no dependencies. It is installed into
`BepInEx\plugins\<file name>\`.

## What happens at game start

The manager's preloader patcher (`BepInEx\patchers\BackstagePass.ModManager\`) runs before any plugin loads:

1. Reads every entry in `Mods\` (zips, folders, loose dlls). Names starting with `.` or `_`, and `*.txt`, `*.md`, `*.bak`, `*.tmp`, `*.part` are ignored.
2. Validates each manifest and package (listed plugin files present, content folders not empty). Broken or
   incomplete zips are reported and skipped; they never stop other mods or the game.
3. Same id more than once: the highest version is used, the others are reported as duplicates.
4. Mods disabled in the in-game menu are skipped. Incompatible pairs and dependency cycles are reported.
5. Dependencies are checked (repeatedly, so a mod whose dependency is held back is held back too).
6. Installs/updates plugin files into `BepInEx\plugins\<id>\`, removes the plugin files of mods that were
   disabled, removed from `Mods\`, or no longer valid; installs/removes content; merges config defaults.
7. Writes a status report that the in-game menu shows.

It only ever deletes files it installed itself (every installed file is recorded). Files a plugin writes next
to its dll are kept. If `BepInEx\plugins\<id>\` already exists and was not created by the manager (a manual
install), the mod is not installed and the menu says why. When nothing changed since the last start (sizes and
modification times of everything in `Mods\`, the enabled/disabled state and the installed files), the sync is
skipped; the check takes a few milliseconds.

Code mods cannot be unloaded from a running game, so enabling, disabling, installing, updating or removing a
mod with plugins takes effect on the next start (the menu shows "Restart needed" and offers **Restart game**).

### Files

| Path | Owner | Purpose |
|---|---|---|
| `<game>\Mods\` | player | Drop mod zips here. |
| `<game>\Mods\.content\<id>\` | manager | Extracted content (songs). |
| `<game>\Mods\.removed\` | player | Mods removed from the in-game menu (moved, not deleted). |
| `<game>\Mods\<name>.zip.bak` | manager | Previous zip after an in-game update; deleted after the next successful start. |
| `BepInEx\plugins\<id>\` | manager | Installed plugin files. |
| `BepInEx\config\backstagepass.modmanager.json` | player (via menu) | Disabled mods, pending update backups. |
| `BepInEx\config\backstagepass.modmanager.installed.json` | manager | Every file the manager installed. |
| `BepInEx\config\backstagepass.modmanager.status.json` | manager | Last startup sync report. |

## Updates

With `"updates": { "github": "owner/repo" }`, **Check for updates** in the menu asks
`https://api.github.com/repos/owner/repo/releases/latest` (unauthenticated, at most once per mod per session,
respecting GitHub's rate-limit headers). If the release tag (`v1.2.0` or `1.2.0`) is newer than the installed
version, **Update** downloads the release asset that ends in `.zip` (preferring one whose name starts with the mod
id), checks it is a valid mod with the same id and a higher version, saves it into `Mods\`, renames the old zip to
`.bak` and asks for a restart. Private repositories, repositories without releases, and network errors simply
show "no update info".

So for each release: attach the zip made by `pack-mod.ps1` (`<id>-<version>.zip`) as a release asset and tag
the release with the same version.

## Packing a mod

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-mod.ps1 `
    -Manifest path\to\backstage-mod.json `
    -Plugin path\to\bin\Release\net6.0\MyMod.dll `
    -Out dist
# -> dist\<id>-<version>.zip
```

- `-Plugin` takes one or more files (`-Plugin A.dll,B.dll`). A manifest entry `"plugins/A.dll"` takes the
  `-Plugin` file named `A.dll`; a folder entry `"plugins/"` takes all remaining `-Plugin` files.
  Every `-Plugin` file must be listed, and every listed file must be given.
- `-Content <folder>` when the manifest declares one content type, or `-Content songs=<folder>,config=<folder>`.
- The manifest is validated with the same rules as the manager (id, semver, ranges, paths) and stored unchanged
  at the zip root. The script exits with code 1 and lists every problem otherwise.
- Requires only Windows PowerShell 5.1.

Typical use from another repo's release script:

```powershell
& ..\BackstagePassModManager\tools\pack-mod.ps1 -Manifest mod\backstage-mod.json `
    -Plugin src\bin\Release\net6.0\BackstagePass.ChartEditor.dll -Out dist
if ($LASTEXITCODE) { throw 'pack-mod failed' }
```

## Setup bundles

`tools\pack-setup.ps1 -Version 0.1.0 -Mods a.zip,b.zip` builds `dist\BackstagePass-Setup-<version>.zip`:
`Install.bat` (installs BepInEx if needed, the mod manager, creates `Mods\`, copies the bundled mod zips into
it), `Uninstall.bat`, and a README. See the repository README.
