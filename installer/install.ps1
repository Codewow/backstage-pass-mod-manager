# Backstage Pass setup. Run via Install.bat (double-click).
#  - finds the game through Steam (or asks for the folder)
#  - installs BepInEx 6 IL2CPP if it isn't there (official build, SHA-256 checked)
#  - installs the mod manager (preloader patcher + in-game menu)
#  - creates <game>\Mods\ and copies the mod zips that came with this setup into it
#    (the mod manager installs them when the game starts)
# The game's own files are never touched. Nothing is deleted: replaced mod zips go to Mods\.removed\,
# old manual installs of the same plugins go to BepInEx\backstagepass-legacy\.
param(
    [string]$GameDir,
    [string]$SongsFolder,
    [switch]$Quiet          # no dialogs or prompts: fail instead of asking (for scripted installs)
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$BepUrl  = 'https://builds.bepinex.dev/projects/bepinex_be/794/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.794%2B54792c7.zip'
$BepSha  = '0DB23E255F957D8C8E1EB5FA4C3A02487B14B9440EB2864ABF30E9EC76CA1F60'
$Here    = Split-Path -Parent $MyInvocation.MyCommand.Path
$SetupRoot = Split-Path -Parent $Here
$ModsPayload = Join-Path $SetupRoot 'mods'
. (Join-Path $Here 'common.ps1')

function Fail($m) { Say "`nERROR: $m" Red; exit 1 }

Add-Type -AssemblyName System.Windows.Forms | Out-Null
function Pick-Folder($title) {
    if ($Quiet) { return $null }
    $d = New-Object System.Windows.Forms.FolderBrowserDialog
    $d.Description = $title; $d.ShowNewFolderButton = $false
    if ($d.ShowDialog() -eq 'OK') { return $d.SelectedPath }
    return $null
}

Say "=== Backstage Pass setup ===`n" Cyan

# ---- game folder ----
if (-not $GameDir) { $GameDir = Find-Game $Here }
if (-not $GameDir) {
    Say 'Could not find the game through Steam. Please choose the game folder (the one with GameAssembly.dll in it).' Yellow
    $GameDir = Pick-Folder 'Choose the game folder (contains GameAssembly.dll)'
}
if (-not (Get-GameExe $GameDir)) { Fail "'$GameDir' doesn't look like the game folder (no Unity player .exe with GameAssembly.dll)." }
$GameDir = (Resolve-Path $GameDir).Path
Say "Game folder: $GameDir"

# ---- game must be closed ----
while (Get-GameProcess $GameDir) {
    if ($Quiet) { Fail 'The game is running. Close it and run the setup again.' }
    Say 'The game is running. Close it, then press Enter to continue (or Ctrl+C to cancel).' Yellow
    [void](Read-Host)
}

# ---- payload check ----
$patcherSrc = Join-Path $Here 'patcher'
$pluginSrc  = Join-Path $Here 'plugin'
if (-not (Test-Path (Join-Path $patcherSrc 'BackstagePass.ModManager.Patcher.dll')) -or -not (Test-Path (Join-Path $pluginSrc 'BackstagePass.ModManager.dll'))) {
    Fail "Setup files are missing ($Here). Extract the whole zip before running Install.bat."
}

# ---- BepInEx ----
$bepCore = Join-Path $GameDir 'BepInEx\core\BepInEx.Unity.IL2CPP.dll'
if ((Test-Path $bepCore) -and (Test-Path (Join-Path $GameDir 'winhttp.dll'))) {
    Say 'BepInEx: already installed.'
} else {
    $local = Get-ChildItem $SetupRoot, $Here -Filter 'BepInEx-Unity.IL2CPP-win-x64-*.zip' -ErrorAction SilentlyContinue | Select-Object -First 1
    $zip = if ($local) { $local.FullName } else { Join-Path $env:TEMP 'BackstagePass-BepInEx.zip' }
    if (-not $local) {
        Say 'BepInEx: downloading (about 40 MB) from builds.bepinex.dev ...'
        try { Invoke-WebRequest -Uri $BepUrl -OutFile $zip -UseBasicParsing }
        catch { Fail "Download failed: $($_.Exception.Message)`nCheck your connection, or download the file yourself from`n$BepUrl`nand put it next to Install.bat." }
    }
    $sha = (Get-FileHash $zip -Algorithm SHA256).Hash
    if ($sha -ne $BepSha) { Fail "BepInEx download failed the integrity check (got $sha). Nothing was installed." }
    $tmp = Join-Path $env:TEMP ('BackstagePass-bep-' + [guid]::NewGuid().ToString('N'))
    Expand-Archive -Path $zip -DestinationPath $tmp -Force
    # copy without overwriting anything the user already has in BepInEx\config
    Get-ChildItem $tmp -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($tmp.Length + 1)
        $dst = Join-Path $GameDir $rel
        if ((Test-Path $dst) -and ($rel -like 'BepInEx\config\*')) { return }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
        Copy-Item $_.FullName $dst -Force
    }
    Remove-Item $tmp -Recurse -Force
    if (-not $local) { Remove-Item $zip -Force -ErrorAction SilentlyContinue }
    Say 'BepInEx: installed (6.0.0-be.794).' Green
}

$bep = Join-Path $GameDir 'BepInEx'
$plugins = Join-Path $bep 'plugins'
$patchers = Join-Path $bep 'patchers'
$cfgDir = Join-Path $bep 'config'
New-Item -ItemType Directory -Force -Path $plugins, $patchers, $cfgDir | Out-Null

# ---- mod manager ----
function Install-Files($src, $dst) {
    New-Item -ItemType Directory -Force -Path $dst | Out-Null
    Get-ChildItem $src -File | ForEach-Object {
        Copy-Item $_.FullName (Join-Path $dst $_.Name) -Force
        Unblock-File (Join-Path $dst $_.Name) -ErrorAction SilentlyContinue
    }
}
Install-Files $patcherSrc (Join-Path $patchers $ManagerFolder)
Install-Files $pluginSrc (Join-Path $plugins $ManagerFolder)
Say 'Installed the mod manager (in-game menu: F10).' Green

# ---- Mods folder ----
$mods = Join-Path $GameDir 'Mods'
New-Item -ItemType Directory -Force -Path $mods | Out-Null
$readme = Join-Path $Here 'Mods-README.txt'
if (Test-Path $readme) { Copy-Item $readme (Join-Path $mods 'README.txt') -Force }

# folders the manager owns in BepInEx\plugins (from its install record)
$owned = @{ $ManagerFolder.ToLowerInvariant() = $true }
$recPath = Join-Path $cfgDir 'backstagepass.modmanager.installed.json'
if (Test-Path $recPath) {
    try { $rec = Get-Content $recPath -Raw | ConvertFrom-Json; foreach ($p in $rec.mods.PSObject.Properties) { $owned[$p.Name.ToLowerInvariant()] = $true }; foreach ($d in @($rec.ownedPluginDirs)) { if ($d) { $owned[([string]$d).ToLowerInvariant()] = $true } } } catch { }
}

# Moves an older manual install (a plugins\ folder or loose dll that has one of the mod's dlls) aside, so
# BepInEx doesn't load two copies. Nothing is deleted.
function Move-LegacyCopies($modId, $dlls) {
    if (-not $dlls -or $dlls.Count -eq 0) { return }
    $legacy = Join-Path $bep 'backstagepass-legacy'
    foreach ($item in @(Get-ChildItem $plugins -ErrorAction SilentlyContinue)) {
        $name = $item.Name.ToLowerInvariant()
        if ($owned.ContainsKey($name) -or $name -eq $modId.ToLowerInvariant()) { continue }
        $hit = $false
        if ($item.PSIsContainer) {
            foreach ($d in $dlls) { if (Get-ChildItem $item.FullName -Recurse -File -Filter $d -ErrorAction SilentlyContinue | Select-Object -First 1) { $hit = $true } }
        } elseif ($dlls -contains $item.Name) { $hit = $true }
        if (-not $hit) { continue }
        New-Item -ItemType Directory -Force -Path $legacy | Out-Null
        $dst = Get-FreePath $legacy $item.Name
        Move-Item -LiteralPath $item.FullName -Destination $dst
        Say "Moved old copy plugins\$($item.Name) to BepInEx\backstagepass-legacy\ (now managed by the mod manager)" Yellow
    }
}

$installedIds = @()
$modZips = @(Get-ChildItem $ModsPayload -Filter *.zip -File -ErrorAction SilentlyContinue)
foreach ($z in $modZips) {
    $info = Read-ModZip $z.FullName
    if (-not $info -or -not $info.Id) { Say "Skipped $($z.Name): not a mod zip (no readable backstage-mod.json)." Yellow; continue }
    # older copies of the same mod under another file name -> Mods\.removed\
    foreach ($old in @(Get-ChildItem $mods -Filter *.zip -File -ErrorAction SilentlyContinue)) {
        if ($old.Name -ieq $z.Name) { continue }
        $oi = Read-ModZip $old.FullName
        if ($oi -and $oi.Id -ieq $info.Id) {
            $removed = Join-Path $mods '.removed'
            New-Item -ItemType Directory -Force -Path $removed | Out-Null
            Move-Item -LiteralPath $old.FullName -Destination (Get-FreePath $removed $old.Name)
            Say "Replaced $($old.Name) (v$($oi.Version)); the old zip is in Mods\.removed\" Yellow
        }
    }
    Move-LegacyCopies $info.Id $info.Dlls
    Copy-Item $z.FullName (Join-Path $mods $z.Name) -Force
    Unblock-File (Join-Path $mods $z.Name) -ErrorAction SilentlyContinue
    $installedIds += $info.Id
    Say "Added mod: $($info.Name) $($info.Version)" Green
}

# ---- songs folder (only when the song loader comes with this setup) ----
if ($installedIds -contains 'backstagepass.songloader') {
    $cfg = Join-Path $cfgDir 'local.backstagepass.cfg'
    $current = $null
    if (Test-Path $cfg) {
        $line = Get-Content $cfg | Where-Object { $_ -match '^\s*SongsFolder\s*=' } | Select-Object -First 1
        if ($line) { $current = ($line -split '=', 2)[1].Trim() }
    }
    if ($SongsFolder) { $current = $null }
    if (-not ($current -and (Test-Path $current))) {
        if (-not $SongsFolder) {
            $docs = [Environment]::GetFolderPath('MyDocuments')
            foreach ($c in @((Join-Path $docs 'Clone Hero\Songs'), (Join-Path $env:USERPROFILE 'Documents\Clone Hero\Songs'), (Join-Path $docs 'YARG\Songs'))) {
                if ((Test-Path $c) -and (Get-ChildItem $c -Recurse -Filter song.ini -ErrorAction SilentlyContinue | Select-Object -First 1)) { $SongsFolder = $c; break }
            }
        }
        if (-not $SongsFolder -and -not $Quiet) {
            Say 'Choose the folder that contains your own songs (folders with song.ini), or cancel to skip.' Yellow
            $SongsFolder = Pick-Folder 'Choose your songs folder (song.ini + notes.chart/notes.mid + audio, any depth)'
        }
        if ($SongsFolder) {
            if (Test-Path $cfg) {
                $text = Get-Content $cfg -Raw
                if ($text -match '(?m)^\s*SongsFolder\s*=') { $text = [regex]::Replace($text, '(?m)^\s*SongsFolder\s*=.*$', "SongsFolder = $SongsFolder") }
                elseif ($text -match '\[General\]') { $text = $text -replace '\[General\]', "[General]`r`n`r`nSongsFolder = $SongsFolder" }
                else { $text = "[General]`r`n`r`nSongsFolder = $SongsFolder`r`n`r`n" + $text }
                Set-Content -Path $cfg -Value $text -Encoding UTF8 -NoNewline
            } else {
                Set-Content -Path $cfg -Encoding UTF8 -Value "[General]`r`n`r`nSongsFolder = $SongsFolder"
            }
            Say "Songs folder: $SongsFolder"
        } else {
            Say 'No songs folder set (songs from mod packs still work). Set SongsFolder later in BepInEx\config\local.backstagepass.cfg.' Yellow
        }
    }
}

Say "`nDone! Start the game from Steam as usual." Green
Say 'The first start after installing BepInEx takes a minute or two longer (it prepares the game once).'
Say 'More mods: drop their zips into the game''s Mods folder. In the game, press F10 for the mod menu.'
Say "Mods folder: $mods"
exit 0
