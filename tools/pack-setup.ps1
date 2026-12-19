<#
.SYNOPSIS
  Builds BackstagePass-Setup-<version>.zip: Install.bat / Uninstall.bat + the mod manager + mod zips.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-setup.ps1 -Version 0.1.0 `
      -Mods ..\BackstagePass\dist\backstagepass.songloader-0.3.0.zip, ..\x\dist\some.mod-1.0.0.zip

.NOTES
  -PatcherDll / -PluginDll  use prebuilt manager dlls instead of building src\ (Release).
  -BepInExZip               bundle the BepInEx zip so Install.bat works offline (checked against the pinned SHA-256).
  Output: <Out>\BackstagePass-Setup-<version>.zip (default Out = dist\).
#>
param(
    [string]$Version = '0.1.0',
    [string[]]$Mods = @(),
    [string]$PatcherDll,
    [string]$PluginDll,
    [string]$BepInExZip,
    [string]$Out
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if (-not $Out) { $Out = Join-Path $root 'dist' }
$Mods = @($Mods | ForEach-Object { $_ -split ',' } | Where-Object { $_ -and $_.Trim() } | ForEach-Object { $_.Trim() })
. (Join-Path $root 'installer\common.ps1')

function Build($proj, $name) {
    $dotnet = if (Get-Command dotnet -ErrorAction SilentlyContinue) { 'dotnet' } else { Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe' }
    $o = Join-Path $env:TEMP ("bpmm-pack-$name-" + [guid]::NewGuid().ToString('N').Substring(0, 6))
    & $dotnet build $proj -c Release -o $o --nologo -v q | Out-Host
    if ($LASTEXITCODE) { throw "build failed: $proj" }
    return (Join-Path $o "$name.dll")
}
if (-not $PatcherDll) { $PatcherDll = Build (Join-Path $root 'src\Patcher\BackstagePass.ModManager.Patcher.csproj') 'BackstagePass.ModManager.Patcher' }
if (-not $PluginDll)  { $PluginDll  = Build (Join-Path $root 'src\Menu\BackstagePass.ModManager.csproj') 'BackstagePass.ModManager' }

New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$name = "BackstagePass-Setup-$Version"
$stage = Join-Path $env:TEMP ("bpmm-stage-" + [guid]::NewGuid().ToString('N').Substring(0, 6))
$top = Join-Path $stage $name
$files = Join-Path $top 'files'
New-Item -ItemType Directory -Force -Path (Join-Path $files 'patcher'), (Join-Path $files 'plugin'), (Join-Path $top 'mods') | Out-Null

Copy-Item $PatcherDll (Join-Path $files 'patcher\BackstagePass.ModManager.Patcher.dll')
Copy-Item $PluginDll (Join-Path $files 'plugin\BackstagePass.ModManager.dll')
foreach ($f in 'install.ps1', 'uninstall.ps1', 'common.ps1', 'Mods-README.txt') { Copy-Item (Join-Path $root "installer\$f") $files }
foreach ($f in 'Install.bat', 'Uninstall.bat') { Copy-Item (Join-Path $root "installer\$f") $top }
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $top 'LICENSE.txt')
if ($BepInExZip) { Copy-Item $BepInExZip $top }

$list = @()
foreach ($z in $Mods) {
    if (-not (Test-Path $z -PathType Leaf)) { throw "mod zip not found: $z" }
    $info = Read-ModZip $z
    if (-not $info -or -not $info.Id) { throw "$z is not a mod zip (no readable backstage-mod.json); build it with tools\pack-mod.ps1" }
    Copy-Item $z (Join-Path $top 'mods')
    $list += "  - $($info.Name) $($info.Version)"
}

@"
Backstage Pass setup $Version

1. Close the game.
2. Double-click Install.bat.
3. Start the game from Steam.

Included mods:
$(if ($list) { $list -join "`r`n" } else { '  (none - drop mod zips into the game''s Mods folder)' })

More mods later: drop their zips into <game folder>\Mods\ and start the game.
In the game, press F10 (or use the Backstage entry on the main menu) to see,
enable/disable and configure mods, and to check for updates.

Uninstall: double-click Uninstall.bat. Your mod zips, songs and settings are kept.
"@ | Set-Content (Join-Path $top 'README.txt') -Encoding UTF8

$zipPath = Join-Path $Out "$name.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
# entries written one by one with forward slashes (Compress-Archive / CreateFromDirectory on Windows PowerShell 5.1 use '\')
$fs = [IO.File]::Open($zipPath, [IO.FileMode]::CreateNew)
try {
    $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($f in Get-ChildItem $stage -Recurse -File) {
            $rel = $f.FullName.Substring($stage.Length + 1).Replace('\', '/')
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.FullName, $rel, [System.IO.Compression.CompressionLevel]::Optimal)
        }
        [void]$zip.CreateEntry("$name/mods/")   # keep the (possibly empty) mods folder
    } finally { $zip.Dispose() }
} finally { $fs.Dispose() }
Remove-Item $stage -Recurse -Force
Write-Host "Packed $zipPath" -ForegroundColor Green
exit 0
