<#
.SYNOPSIS
  Packs a Backstage Pass mod: validates backstage-mod.json and writes <id>-<version>.zip.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-mod.ps1 `
      -Manifest mod\backstage-mod.json -Plugin src\bin\Release\net6.0\MyMod.dll -Out dist

.EXAMPLE
  # several plugin files, and content folders by type
  tools\pack-mod.ps1 -Manifest backstage-mod.json -Plugin A.dll,B.dll -Content songs=D:\packs\songs -Out dist

.NOTES
  -Plugin   files to put where the manifest's "plugins" entries say. A file entry ("plugins/A.dll") takes the
            -Plugin file with that name; a folder entry ("plugins/") takes every -Plugin file not matched by name.
  -Content  a folder (when the manifest declares exactly one content type) or type=folder pairs. Copied
            recursively to the folder the manifest gives for that type.
  The manifest file is stored unchanged at the zip root. Exit code 1 on any validation error.
  See docs/mod-format.md.
#>
param(
    [Parameter(Mandatory = $true)][string]$Manifest,
    [string[]]$Plugin = @(),
    [string[]]$Content = @(),
    [Parameter(Mandatory = $true)][string]$Out
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$script:Errors = New-Object System.Collections.Generic.List[string]
function Err($m) { $script:Errors.Add($m) }
function Done {
    if ($script:Errors.Count -gt 0) {
        Write-Host "pack-mod: $($script:Errors.Count) problem(s) in $Manifest" -ForegroundColor Red
        foreach ($e in $script:Errors) { Write-Host "  - $e" -ForegroundColor Red }
        exit 1
    }
}

# "a,b" arrives as one string when called with -File; split it.
$Plugin = @($Plugin | ForEach-Object { $_ -split ',' } | Where-Object { $_ -and $_.Trim() } | ForEach-Object { $_.Trim() })
$Content = @($Content | ForEach-Object { $_ -split ',' } | Where-Object { $_ -and $_.Trim() } | ForEach-Object { $_.Trim() })

# ---------------------------------------------------------------- read manifest (JSON with comments / trailing commas)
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
    # trailing commas before } or ]
    return [regex]::Replace($sb.ToString(), ',(\s*[}\]])', '$1')
}

if (-not (Test-Path $Manifest -PathType Leaf)) { Err "manifest not found: $Manifest"; Done }
$Manifest = (Resolve-Path $Manifest).Path
$raw = [IO.File]::ReadAllText($Manifest)
try { $m = (Remove-JsonComments $raw) | ConvertFrom-Json } catch { Err "backstage-mod.json is not valid JSON: $($_.Exception.Message)"; Done }
if ($m -isnot [psobject] -or $m -is [array]) { Err 'backstage-mod.json must contain a JSON object'; Done }

function Has($o, $n) { return $null -ne $o -and ($o.PSObject.Properties.Name -contains $n) }
function Props($o) { if ($null -eq $o) { return @() }; return @($o.PSObject.Properties) }

$IdRx = '^[a-z0-9](?:[a-z0-9_-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9_-]*[a-z0-9])?)*$'
$SemverRx = '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$'
$RangeTokRx = '^(?:\^|~|>=|<=|>|<|=)?v?(?:\d+|[xX*])(?:\.(?:\d+|[xX*])){0,2}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$'
function Test-Id($id) { return ($id -is [string]) -and $id.Length -le 64 -and ($id -cmatch $IdRx) }
function Test-Range($r) {
    if ($r -isnot [string]) { return $false }
    foreach ($alt in ($r -split '\|\|')) {
        $t = $alt.Trim() -replace ',', ' '
        if ($t -eq '' -and $r.Trim() -ne '') { return $false }
        $t = [regex]::Replace($t, '(>=|<=|>|<|=|\^|~)\s+', '$1')
        foreach ($tok in ($t -split '\s+' | Where-Object { $_ })) { if ($tok -ne '-' -and $tok -notmatch $RangeTokRx) { return $false } }
    }
    return $true
}
function Normalize-PackagePath($p, [switch]$AllowRoot) {
    if ($p -isnot [string]) { return $null }
    $q = $p.Trim().Replace('\', '/')
    if ($q.StartsWith('./')) { $q = $q.Substring(2) }
    if ($q.StartsWith('/') -or $q.Contains(':')) { return $null }
    $q = $q.TrimEnd('/')
    if ($q -eq '' -or $q -eq '.') { if ($AllowRoot) { return '' } else { return $null } }
    foreach ($seg in $q.Split('/')) { if ($seg -eq '' -or $seg -eq '.' -or $seg -eq '..') { return $null } }
    return $q
}

foreach ($p in Props $m) {
    if (@('format','id','name','version','author','description','website','updates','dependencies','incompatible','plugins','content') -notcontains $p.Name) {
        Write-Host "  warning: unknown field '$($p.Name)' ignored" -ForegroundColor Yellow
    }
}
if (-not (Has $m 'format')) { Err "missing 'format' (use 1)" } elseif ($m.format -ne 1) { Err "'format' must be 1" }
if (-not (Has $m 'id')) { Err "missing 'id'" } elseif (-not (Test-Id $m.id)) { Err "'id' `"$($m.id)`" is invalid: lowercase letters, digits, '.', '-', '_' (e.g. yourname.coolmod), at most 64 characters" } elseif ($m.id -eq 'backstagepass.modmanager') { Err "'id' backstagepass.modmanager is reserved" }
if (-not (Has $m 'name') -or $m.name -isnot [string] -or -not $m.name.Trim()) { Err "missing 'name'" }
if (-not (Has $m 'version')) { Err "missing 'version'" } elseif ($m.version -isnot [string] -or $m.version -notmatch $SemverRx) { Err "'version' `"$($m.version)`" is not a semantic version (MAJOR.MINOR.PATCH, e.g. 1.0.0)" }
foreach ($f in 'author', 'description', 'website') { if ((Has $m $f) -and $null -ne $m.$f -and $m.$f -isnot [string]) { Err "'$f' must be a string" } }
if ((Has $m 'website') -and $m.website -and $m.website -notmatch '^https?://\S+$') { Err "'website' must be an http(s) URL" }
if (Has $m 'updates') {
    if ((Has $m.updates 'github') -and ($m.updates.github -isnot [string] -or $m.updates.github -notmatch '^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9._-]{1,100}$')) { Err "'updates.github' must be `"owner/repo`"" }
}
if (Has $m 'dependencies') {
    if ($m.dependencies -isnot [psobject] -or $m.dependencies -is [array]) { Err "'dependencies' must be an object of `"mod id`": `"version range`"" }
    else { foreach ($d in Props $m.dependencies) {
        if (-not (Test-Id $d.Name)) { Err "dependency id `"$($d.Name)`" is invalid" }
        elseif ($d.Name -eq $m.id) { Err 'a mod cannot depend on itself' }
        if (-not (Test-Range $d.Value)) { Err "dependency `"$($d.Name)`": `"$($d.Value)`" is not a version range (e.g. >=1.0.0, ^1.2.0)" }
    } }
}
if (Has $m 'incompatible') {
    if ($m.incompatible -isnot [array] -and $null -ne $m.incompatible) { Err "'incompatible' must be an array of mod ids" }
    else { foreach ($i in @($m.incompatible)) { if (-not (Test-Id $i)) { Err "'incompatible' entry `"$i`" is not a mod id" } } }
}

# ---------------------------------------------------------------- map files into the zip
$entries = [ordered]@{}   # zip path -> source file
$pluginFiles = @{}
foreach ($p in $Plugin) {
    if (-not (Test-Path $p -PathType Leaf)) { Err "plugin file not found: $p"; continue }
    $full = (Resolve-Path $p).Path
    $pluginFiles[[IO.Path]::GetFileName($full).ToLowerInvariant()] = $full
}
$used = @{}
$pluginEntries = @()
if (Has $m 'plugins') {
    if ($m.plugins -isnot [array] -and $null -ne $m.plugins) { $pluginEntries = @($m.plugins) } else { $pluginEntries = @($m.plugins) }
    if ($m.plugins -is [string]) { Err "'plugins' must be an array of paths" ; $pluginEntries = @() }
}
$folderEntries = @()
foreach ($e in $pluginEntries) {
    $n = Normalize-PackagePath $e
    if ($null -eq $n) { Err "'plugins' entry `"$e`" must be a relative path inside the mod (no '..', no drive)"; continue }
    if ($e.Trim().EndsWith('/') -or $e.Trim().EndsWith('\')) { $folderEntries += $n; continue }
    $name = [IO.Path]::GetFileName($n).ToLowerInvariant()
    if ($pluginFiles.ContainsKey($name)) { $entries[$n] = $pluginFiles[$name]; $used[$name] = $true }
    else { Err "'plugins' lists `"$e`" but no -Plugin file named $([IO.Path]::GetFileName($n)) was given" }
}
$rest = @($pluginFiles.Keys | Where-Object { -not $used.ContainsKey($_) })
if ($rest.Count -gt 0) {
    if ($folderEntries.Count -ge 1) { foreach ($k in $rest) { $entries["$($folderEntries[0])/$([IO.Path]::GetFileName($pluginFiles[$k]))"] = $pluginFiles[$k] } }
    else { foreach ($k in $rest) { Err "-Plugin $([IO.Path]::GetFileName($pluginFiles[$k])) is not listed in the manifest's 'plugins'" } }
}
foreach ($f in $folderEntries) { if (-not ($entries.Keys | Where-Object { $_.StartsWith("$f/") })) { Err "'plugins' folder `"$f/`" would be empty: pass its files with -Plugin" } }

$contentMap = @{}
if (Has $m 'content') {
    if ($m.content -isnot [psobject] -or $m.content -is [array]) { Err "'content' must be an object of `"type`": `"folder`"" }
    else { foreach ($c in Props $m.content) {
        $n = Normalize-PackagePath $c.Value -AllowRoot
        if ($null -eq $n) { Err "'content.$($c.Name)' must be a relative folder inside the mod"; continue }
        if (@('songs', 'config') -notcontains $c.Name) { Write-Host "  warning: content type '$($c.Name)' is not supported by mod manager 0.1 and will be ignored by it" -ForegroundColor Yellow }
        $contentMap[$c.Name] = $n
    } }
}
foreach ($spec in $Content) {
    $type = $null; $dir = $spec
    if ($spec -match '^([A-Za-z]+)=(.+)$' -and -not (Test-Path $spec)) { $type = $Matches[1]; $dir = $Matches[2] }
    if (-not $type) {
        if ($contentMap.Count -ne 1) { Err "-Content $spec : say which content type it is (type=folder); the manifest declares $($contentMap.Count) content types"; continue }
        $type = @($contentMap.Keys)[0]
    }
    if (-not $contentMap.ContainsKey($type)) { Err "-Content ${type}: the manifest has no content.$type"; continue }
    if (-not (Test-Path $dir -PathType Container)) { Err "content folder not found: $dir"; continue }
    $root = (Resolve-Path $dir).Path.TrimEnd('\')
    $prefix = $contentMap[$type]
    $files = @(Get-ChildItem $root -Recurse -File)
    if ($files.Count -eq 0) { Err "content folder is empty: $dir"; continue }
    if ($type -eq 'songs' -and -not ($files | Where-Object { $_.Name -eq 'song.ini' })) { Write-Host "  warning: no song.ini in $dir" -ForegroundColor Yellow }
    foreach ($f in $files) {
        $rel = $f.FullName.Substring($root.Length + 1).Replace('\', '/')
        $zp = if ($prefix) { "$prefix/$rel" } else { $rel }
        $entries[$zp] = $f.FullName
    }
    $contentMap[$type] = '__packed__'
}
foreach ($k in @($contentMap.Keys)) { if ($contentMap[$k] -ne '__packed__' -and @('songs', 'config') -contains $k) { Err "content.$k is declared but no -Content folder was given for it" } }
if ($pluginEntries.Count -eq 0 -and $contentMap.Count -eq 0) { Err "the mod has no 'plugins' and no 'content'" }

Done

# ---------------------------------------------------------------- write the zip
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$zipPath = Join-Path (Resolve-Path $Out).Path "$($m.id)-$($m.version).zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
$fs = [IO.File]::Open($zipPath, [IO.FileMode]::CreateNew)
try {
    $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $me = $zip.CreateEntry('backstage-mod.json')
        $w = New-Object IO.StreamWriter($me.Open(), (New-Object Text.UTF8Encoding($false)))
        $w.Write($raw); $w.Dispose()
        foreach ($k in $entries.Keys) {
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $entries[$k], $k, [System.IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $zip.Dispose() }
} finally { $fs.Dispose() }

Write-Host "Packed $zipPath" -ForegroundColor Green
Write-Host "  backstage-mod.json"
foreach ($k in $entries.Keys) { Write-Host "  $k" }
exit 0
