# Shared helpers for install.ps1 / uninstall.ps1.
$AppId = 4452700   # Steam app id of the supported game

function Say($m, $c = 'Gray') { Write-Host $m -ForegroundColor $c }

# The game's executable: the Unity player .exe that has a matching <name>_Data folder.
function Get-GameExe($dir) {
    if (-not $dir -or -not (Test-Path $dir)) { return $null }
    Get-ChildItem $dir -Filter *.exe -ErrorAction SilentlyContinue |
        Where-Object { (Test-Path (Join-Path $dir ($_.BaseName + '_Data'))) -and (Test-Path (Join-Path $dir 'GameAssembly.dll')) } |
        Select-Object -First 1
}

function Find-Game($startDir) {
    # 1. installer unzipped inside the game folder
    $p = $startDir
    for ($i = 0; $i -lt 4 -and $p; $i++) { if (Get-GameExe $p) { return $p }; $p = Split-Path -Parent $p }
    # 2. Steam libraries -> appmanifest_<AppId>.acf -> installdir
    $roots = @()
    foreach ($k in 'HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam') {
        $v = Get-ItemProperty $k -ErrorAction SilentlyContinue
        if ($v.SteamPath) { $roots += $v.SteamPath }
        if ($v.InstallPath) { $roots += $v.InstallPath }
    }
    $libs = @()
    foreach ($r in $roots) {
        $libs += $r
        $vdf = Join-Path $r 'steamapps\libraryfolders.vdf'
        if (Test-Path $vdf) {
            foreach ($m in [regex]::Matches((Get-Content $vdf -Raw), '"path"\s+"([^"]+)"')) { $libs += ($m.Groups[1].Value -replace '\\\\', '\') }
        }
    }
    foreach ($lib in ($libs | ForEach-Object { $_ -replace '/', '\' } | Select-Object -Unique)) {
        $acf = Join-Path $lib "steamapps\appmanifest_$AppId.acf"
        if (-not (Test-Path $acf)) { continue }
        $m = [regex]::Match((Get-Content $acf -Raw), '"installdir"\s+"([^"]+)"')
        if (-not $m.Success) { continue }
        $p = Join-Path $lib ("steamapps\common\" + $m.Groups[1].Value)
        if (Get-GameExe $p) { return $p }
    }
    return $null
}

# Processes started from the game folder (the game itself).
function Get-GameProcess($dir) {
    $full = (Resolve-Path $dir).Path.TrimEnd('\') + '\'
    Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($full, [StringComparison]::OrdinalIgnoreCase) }
}

# ---- mod zips (see docs/mod-format.md) ----
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Remove-JsonComments([string]$s) {
    $sb = New-Object System.Text.StringBuilder
    $inStr = $false; $i = 0
    while ($i -lt $s.Length) {
        $c = $s[$i]
        if ($inStr) {
            [void]$sb.Append($c)
            if ($c -eq '\' -and $i + 1 -lt $s.Length) { [void]$sb.Append($s[$i + 1]); $i += 2; continue }
            if ($c -eq '"') { $inStr = $false }
            $i++; continue
        }
        if ($c -eq '"') { $inStr = $true; [void]$sb.Append($c); $i++; continue }
        if ($c -eq '/' -and $i + 1 -lt $s.Length -and $s[$i + 1] -eq '/') { while ($i -lt $s.Length -and $s[$i] -ne "`n") { $i++ }; continue }
        if ($c -eq '/' -and $i + 1 -lt $s.Length -and $s[$i + 1] -eq '*') { $j = $s.IndexOf('*/', $i + 2); if ($j -lt 0) { $i = $s.Length } else { $i = $j + 2 }; continue }
        [void]$sb.Append($c); $i++
    }
    return [regex]::Replace($sb.ToString(), ',(\s*[}\]])', '$1')
}

# Reads backstage-mod.json from a mod zip (root, or inside a single top folder).
# Returns @{ Id; Version; Name; Dlls (plugin dll file names) } or $null if the zip is not a readable mod.
function Read-ModZip($zipPath) {
    try {
        $z = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
        try {
            $entry = $z.Entries | Where-Object { $_.FullName -replace '\\', '/' -match '^([^/]+/)?backstage-mod\.json$' } | Sort-Object { $_.FullName.Length } | Select-Object -First 1
            if (-not $entry) { return $null }
            $r = New-Object IO.StreamReader($entry.Open())
            $text = $r.ReadToEnd(); $r.Dispose()
            $m = (Remove-JsonComments $text) | ConvertFrom-Json
            $dlls = @(@($m.plugins) | Where-Object { $_ -is [string] -and $_ -match '\.dll$' } | ForEach-Object { [IO.Path]::GetFileName(($_ -replace '\\', '/')) })
            return @{ Id = [string]$m.id; Version = [string]$m.version; Name = [string]$m.name; Dlls = $dlls }
        } finally { $z.Dispose() }
    } catch { return $null }
}

function Get-FreePath($dir, $name) {
    $p = Join-Path $dir $name
    if (-not (Test-Path -LiteralPath $p)) { return $p }
    $stem = [IO.Path]::GetFileNameWithoutExtension($name); $ext = [IO.Path]::GetExtension($name)
    for ($i = 2; ; $i++) { $p = Join-Path $dir "$stem ($i)$ext"; if (-not (Test-Path -LiteralPath $p)) { return $p } }
}

$ManagerFolder = 'BackstagePass.ModManager'
