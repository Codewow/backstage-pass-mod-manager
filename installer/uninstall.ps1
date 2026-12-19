# Backstage Pass uninstaller. Run via Uninstall.bat.
# Removes the mod manager and every file it installed from your mods (it keeps a record of them).
# Kept: your mod zips in <game>\Mods\, your songs, your settings, plugins you installed yourself.
# Optionally removes BepInEx entirely (only if no other plugins or patchers are installed).
param([string]$GameDir, [switch]$RemoveBepInEx, [switch]$Quiet)

$ErrorActionPreference = 'Stop'
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $Here 'common.ps1')

if (-not $GameDir) { $GameDir = Find-Game $Here }
if (-not (Get-GameExe $GameDir)) { Say 'Game folder not found. Run: Uninstall.bat -GameDir "<game folder>"' Red; exit 1 }
$GameDir = (Resolve-Path $GameDir).Path
if (Get-GameProcess $GameDir) { Say 'Close the game first, then run Uninstall.bat again.' Red; exit 1 }

$bep = Join-Path $GameDir 'BepInEx'
$plugins = Join-Path $bep 'plugins'
$patchers = Join-Path $bep 'patchers'
$cfgDir = Join-Path $bep 'config'

function Remove-EmptyUp($dir, $stop) {
    while ($dir -and $dir.Length -gt $stop.Length -and (Test-Path -LiteralPath $dir) -and -not (Get-ChildItem -LiteralPath $dir -Force | Select-Object -First 1)) {
        Remove-Item -LiteralPath $dir -Force
        $dir = Split-Path -Parent $dir
    }
}
function Remove-Recorded($root, $rels) {
    $rootFull = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    foreach ($rel in @($rels)) {
        if (-not $rel) { continue }
        $p = [IO.Path]::GetFullPath((Join-Path $root $rel))
        if (-not $p.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { continue }
        if (Test-Path -LiteralPath $p -PathType Leaf) { Remove-Item -LiteralPath $p -Force }
        Remove-EmptyUp (Split-Path -Parent $p) $rootFull.TrimEnd('\')
    }
}

# ---- files installed from mods ----
$recPath = Join-Path $cfgDir 'backstagepass.modmanager.installed.json'
if (Test-Path $recPath) {
    try {
        $rec = Get-Content $recPath -Raw | ConvertFrom-Json
        foreach ($p in $rec.mods.PSObject.Properties) {
            Remove-Recorded $plugins $p.Value.pluginFiles
            Remove-Recorded $GameDir $p.Value.contentFiles
            Say "Removed installed files of $($p.Name)" Green
        }
        # song folders the manager added to the song loader's settings
        $loaderCfg = Join-Path $cfgDir 'local.backstagepass.cfg'
        $managed = @($rec.managedSongFolders | Where-Object { $_ })
        if ($managed.Count -gt 0 -and (Test-Path $loaderCfg)) {
            $text = Get-Content $loaderCfg -Raw
            $m = [regex]::Match($text, '(?m)^(\s*ExtraSongFolders\s*=)(.*)$')
            if ($m.Success) {
                $keep = @($m.Groups[2].Value.Split(';') | ForEach-Object { $_.Trim() } | Where-Object { $_ -and ($managed -notcontains $_) })
                $text = $text.Substring(0, $m.Index) + $m.Groups[1].Value + ' ' + ($keep -join ';') + $text.Substring($m.Index + $m.Length)
                Set-Content -Path $loaderCfg -Value $text -Encoding UTF8 -NoNewline
            }
        }
        Remove-Item $recPath -Force
    } catch { Say "Could not read the mod manager's install record ($($_.Exception.Message)); mod files were left in place." Yellow }
}
foreach ($f in 'backstagepass.modmanager.status.json') { $p = Join-Path $cfgDir $f; if (Test-Path $p) { Remove-Item $p -Force } }
$content = Join-Path $GameDir 'Mods\.content'
if (Test-Path $content) { Remove-EmptyUp $content (Join-Path $GameDir 'Mods') }

# ---- the manager itself ----
foreach ($d in (Join-Path $plugins $ManagerFolder), (Join-Path $patchers $ManagerFolder)) {
    if (Test-Path $d) { Remove-Item $d -Recurse -Force; Say "Removed $($d.Substring($GameDir.Length + 1))" Green }
}

# ---- BepInEx (optional) ----
$others = @(Get-ChildItem $plugins, $patchers, (Join-Path $bep 'backstagepass-legacy') -Recurse -Filter *.dll -ErrorAction SilentlyContinue)
if (-not $RemoveBepInEx -and -not $Quiet -and $others.Count -eq 0) {
    $a = Read-Host 'Also remove BepInEx (the mod loader) completely? No other mods are installed. [y/N]'
    $RemoveBepInEx = $a -match '^[yY]'
}
if ($RemoveBepInEx) {
    if ($others.Count -gt 0) { Say 'Other plugins are installed in BepInEx, so BepInEx was left in place.' Yellow }
    else {
        foreach ($n in 'BepInEx', 'dotnet', 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version', 'changelog.txt') {
            $p = Join-Path $GameDir $n; if (Test-Path $p) { Remove-Item $p -Recurse -Force }
        }
        Say 'Removed BepInEx. The game is back to stock.' Green
    }
}
Say "`nUninstalled. Your mod zips are still in $(Join-Path $GameDir 'Mods') (delete that folder if you don't want them)." Green
exit 0
