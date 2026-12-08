#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$ConfigDir,
    [string]$UrlfileRoot,
    [ValidatePattern('\A(?:|(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))\z')][string]$Version = '',
    [switch]$BootstrapOnly,
    [switch]$SyncBack,
    [switch]$ValidateLocal
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$invariant = [Globalization.CultureInfo]::InvariantCulture
$semVerPattern = '\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z'
$syncScript = Join-Path $PSScriptRoot 'Sync-RemoteConfig.ps1'

if (-not (Test-Path -LiteralPath $syncScript -PathType Leaf)) {
    throw "Required script is missing: $syncScript"
}
if (-not $ConfigDir) {
    $ConfigDir = Join-Path $RepoRoot 'remote-config'
}

function Assert-SemVer([string]$Candidate) {
    if ($Candidate -cnotmatch $semVerPattern) {
        throw "Version must be SemVer MAJOR.MINOR.PATCH: '$Candidate'."
    }
    foreach ($segment in $Candidate.Split('.')) {
        [int]$part = 0
        if (-not [int]::TryParse($segment, [Globalization.NumberStyles]::None, $invariant, [ref]$part)) {
            throw "Version segment out of range: '$Candidate'."
        }
    }
}

function Resolve-AppVersion([string]$Root, [string]$Override) {
    $candidate = $Override
    if ([string]::IsNullOrEmpty($candidate)) {
        $propsPath = Join-Path $Root 'Directory.Build.props'
        if (-not (Test-Path -LiteralPath $propsPath -PathType Leaf)) {
            throw "Could not locate $propsPath to determine AppVersion."
        }
        [xml]$props = [IO.File]::ReadAllText($propsPath, $utf8)
        $node = $props.SelectSingleNode('/Project/PropertyGroup/AppVersion')
        if ($null -eq $node -or [string]::IsNullOrWhiteSpace($node.InnerText)) {
            throw "Could not find <AppVersion> in $propsPath."
        }
        $candidate = $node.InnerText.Trim()
    }

    Assert-SemVer $candidate
    return $candidate
}

function Assert-RegularPath([string]$Path, [switch]$Directory) {
    $attributes = [IO.File]::GetAttributes($Path)
    $isDir = [bool]($attributes -band [IO.FileAttributes]::Directory)
    if ($isDir -ne $Directory.IsPresent -or ($attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected file type or filesystem link: $Path"
    }
}

function Read-ValidatedUtf8([string]$Path) {
    Assert-RegularPath $Path
    try { return [IO.File]::ReadAllText($Path, $utf8) }
    catch { throw "Could not read '$Path' as valid UTF-8 text." }
}

function Write-FileIfChanged([string]$Destination, [byte[]]$Bytes) {
    $dir = [IO.Path]::GetDirectoryName($Destination)
    $null = [IO.Directory]::CreateDirectory($dir)
    if ([IO.File]::Exists($Destination)) {
        Assert-RegularPath $Destination
        $existing = [IO.File]::ReadAllBytes($Destination)
        if ($existing.Length -eq $Bytes.Length) {
            $same = $true
            for ($i = 0; $i -lt $Bytes.Length; $i++) {
                if ($existing[$i] -ne $Bytes[$i]) { $same = $false; break }
            }
            if ($same) { return $false }
        }
    }

    $temp = [IO.Path]::Combine($dir, '.remote-config-copy-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllBytes($temp, $Bytes)
        if ([IO.File]::Exists($Destination)) {
            [IO.File]::Replace($temp, $Destination, [NullString]::Value)
        } else {
            [IO.File]::Move($temp, $Destination)
        }
        return $true
    } finally {
        if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
    }
}

function Copy-ValidatedFile([string]$Source, [string]$Destination) {
    $null = Read-ValidatedUtf8 $Source
    $bytes = [IO.File]::ReadAllBytes($Source)
    return Write-FileIfChanged $Destination $bytes
}

function Get-LocalConfigInventory([string]$Dir) {
    $nodesPath = $null
    $presetsPath = $null
    $releases = [Collections.Generic.List[object]]::new()

    if (Test-Path -LiteralPath $Dir -PathType Container) {
        Assert-RegularPath $Dir -Directory
        $nodesCandidate = Join-Path $Dir 'nodes-v1.json'
        if (Test-Path -LiteralPath $nodesCandidate -PathType Leaf) {
            $null = Read-ValidatedUtf8 $nodesCandidate
            $nodesPath = $nodesCandidate
        }

        $presetsCandidate = Join-Path $Dir 'tunnel-presets-v1.json'
        if (Test-Path -LiteralPath $presetsCandidate -PathType Leaf) {
            $null = Read-ValidatedUtf8 $presetsCandidate
            $presetsPath = $presetsCandidate
        }

        $releasesDir = Join-Path $Dir 'releases'
        if (Test-Path -LiteralPath $releasesDir -PathType Container) {
            Assert-RegularPath $releasesDir -Directory
            foreach ($entry in (Get-ChildItem -LiteralPath $releasesDir -Force | Sort-Object -Property Name)) {
                if ($entry.PSIsContainer) {
                    throw "Unexpected directory inside remote-config/releases: $($entry.Name)"
                }
                if ($entry.Name -ceq '.gitkeep') { continue }
                if ($entry.Name -cnotmatch '\A((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))\.md\z') {
                    throw "Unexpected file in remote-config/releases: '$($entry.Name)'. Expected '<MAJOR.MINOR.PATCH>.md'."
                }
                $releaseVersion = $Matches[1]
                Assert-SemVer $releaseVersion
                $text = Read-ValidatedUtf8 $entry.FullName
                if ([string]::IsNullOrWhiteSpace($text)) {
                    throw "Release notes file must not be blank: '$($entry.FullName)'."
                }
                $releases.Add([pscustomobject]@{
                    Name    = $entry.Name
                    Version = $releaseVersion
                    Path    = $entry.FullName
                })
            }
        }
    }

    $releaseList = $releases.ToArray()
    return [pscustomobject]@{
        HasAny      = [bool]($nodesPath -or $presetsPath -or $releaseList.Count -gt 0)
        NodesPath   = $nodesPath
        PresetsPath = $presetsPath
        Releases    = $releaseList
    }
}

function Copy-LocalOverlay($Inventory, [string]$TargetUrlfileRoot) {
    $jsonDir = Join-Path (Join-Path $TargetUrlfileRoot 'file') 'json'
    $releasesDir = Join-Path (Join-Path $TargetUrlfileRoot 'file') 'releases'
    $copied = [Collections.Generic.List[string]]::new()

    if ($Inventory.NodesPath) {
        $dst = Join-Path $jsonDir 'nodes-v1.json'
        if (Copy-ValidatedFile $Inventory.NodesPath $dst) { $copied.Add('file/json/nodes-v1.json') }
    }
    if ($Inventory.PresetsPath) {
        $dst = Join-Path $jsonDir 'tunnel-presets-v1.json'
        if (Copy-ValidatedFile $Inventory.PresetsPath $dst) { $copied.Add('file/json/tunnel-presets-v1.json') }
    }
    foreach ($release in @($Inventory.Releases)) {
        $dst = Join-Path $releasesDir $release.Name
        if (Copy-ValidatedFile $release.Path $dst) { $copied.Add("file/releases/$($release.Name)") }
    }
    return $copied.ToArray()
}

function Sync-MissingAssetsBack([string]$SourceUrlfileRoot, [string]$TargetConfigDir, [string]$TargetVersion) {
    $fileDir = Join-Path $SourceUrlfileRoot 'file'
    $jsonDir = Join-Path $fileDir 'json'
    $releasesDir = Join-Path $fileDir 'releases'

    $pairs = @(
        @{ Source = (Join-Path $jsonDir 'nodes-v1.json'); Target = (Join-Path $TargetConfigDir 'nodes-v1.json'); Label = 'remote-config/nodes-v1.json' }
        @{ Source = (Join-Path $jsonDir 'tunnel-presets-v1.json'); Target = (Join-Path $TargetConfigDir 'tunnel-presets-v1.json'); Label = 'remote-config/tunnel-presets-v1.json' }
        @{ Source = (Join-Path $releasesDir "$TargetVersion.md"); Target = (Join-Path (Join-Path $TargetConfigDir 'releases') "$TargetVersion.md"); Label = "remote-config/releases/$TargetVersion.md" }
    )

    $synced = [Collections.Generic.List[string]]::new()
    foreach ($pair in $pairs) {
        if (-not (Test-Path -LiteralPath $pair.Target -PathType Leaf) -and (Test-Path -LiteralPath $pair.Source -PathType Leaf)) {
            $null = Copy-ValidatedFile $pair.Source $pair.Target
            $synced.Add($pair.Label)
        }
    }
    return $synced.ToArray()
}

$resolvedVersion = Resolve-AppVersion $RepoRoot $Version

if ($ValidateLocal) {
    $inventory = Get-LocalConfigInventory $ConfigDir
    if (-not $inventory.HasAny) {
        Write-Host 'No local remote-config files found; skipping catalog validation.'
        return
    }

    $tmpBase = if ($env:CLAUDE_JOB_DIR) { Join-Path $env:CLAUDE_JOB_DIR 'tmp' } else { [IO.Path]::GetTempPath() }
    $tempRoot = Join-Path $tmpBase ('opl-validate-remote-config-' + [Guid]::NewGuid().ToString('N'))
    try {
        $tempJsonDir = Join-Path (Join-Path $tempRoot 'file') 'json'
        $null = [IO.Directory]::CreateDirectory($tempJsonDir)
        $syntheticPreset = @'
{
  "servers": [
    {"ServerHost": "main.example.invalid", "ServerName": "主节点", "Token": "1"}
  ],
  "presets": [
    {"name": "Example", "note": "Synthetic validation preset", "tunnel": [{"Sport": 25565, "Cport": 0, "type": "tcp"}]}
  ],
  "uplog": "Synthetic validation release notes"
}
'@
        [IO.File]::WriteAllText((Join-Path $tempJsonDir 'preset.json'), $syntheticPreset, $utf8)
        $null = Copy-LocalOverlay $inventory $tempRoot
        & $syncScript -UrlfileRoot $tempRoot -Version $resolvedVersion -Bootstrap
        & $syncScript -UrlfileRoot $tempRoot -Version $resolvedVersion
        Write-Host "Local remote-config validation passed (version $resolvedVersion)."
    } finally {
        if ([IO.Directory]::Exists($tempRoot)) {
            Remove-Item -LiteralPath $tempRoot -Recurse -Force
        }
    }
    return
}

if ([string]::IsNullOrWhiteSpace($UrlfileRoot)) {
    throw 'UrlfileRoot is required unless -ValidateLocal is specified.'
}

if ($BootstrapOnly) {
    & $syncScript -UrlfileRoot $UrlfileRoot -Version $resolvedVersion -Bootstrap
    return
}

$inventory = Get-LocalConfigInventory $ConfigDir
$overlaid = @(Copy-LocalOverlay $inventory $UrlfileRoot)
& $syncScript -UrlfileRoot $UrlfileRoot -Version $resolvedVersion -Bootstrap
& $syncScript -UrlfileRoot $UrlfileRoot -Version $resolvedVersion

$syncedBack = @()
if ($SyncBack) {
    $syncedBack = @(Sync-MissingAssetsBack $UrlfileRoot $ConfigDir $resolvedVersion)
}

Write-Host "Remote config sync completed for version $resolvedVersion (local overlay: $($overlaid.Count), synced back: $($syncedBack.Count))."
