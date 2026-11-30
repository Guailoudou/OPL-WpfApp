#Requires -Version 5.1
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$sync = Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts/Sync-RemoteConfig.ps1'
$utf8 = [Text.UTF8Encoding]::new($false)
$tmp = if ($env:CLAUDE_JOB_DIR) { Join-Path $env:CLAUDE_JOB_DIR 'tmp' } else { [IO.Path]::GetTempPath() }
$root = Join-Path $tmp ('opl-remote-config-' + [Guid]::NewGuid().ToString('N'))
$jsonDir = Join-Path $root 'file/json'
$legacyPath = Join-Path $jsonDir 'preset.json'
$nodesPath = Join-Path $jsonDir 'nodes-v1.json'
$presetsPath = Join-Path $jsonDir 'tunnel-presets-v1.json'
$updatePath = Join-Path $jsonDir 'update.json'
$noticePath = Join-Path $jsonDir 'notice.json'
$releasePath = Join-Path $root 'file/releases/730.md'
$otherRelease = Join-Path $root 'file/releases/731.md'
$argsForSync = @{ UrlfileRoot = $root; Pvn = 730 }

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "Assertion failed: $Message" }
}

function Assert-Rejected([scriptblock]$Run, [string]$Expected) {
    try { & $Run }
    catch {
        if (-not $_.Exception.Message.Contains($Expected)) { throw }
        return
    }
    throw "Expected validation to reject: $Expected"
}

function Read-Text([string]$Path) { [IO.File]::ReadAllText($Path, $utf8) }
function Write-Text([string]$Path, [string]$Text) { [IO.File]::WriteAllText($Path, $Text, $utf8) }
function Get-Hash([string]$Path) { (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash }
function Read-Json([string]$Path) { ConvertFrom-Json -InputObject (Read-Text $Path) }
function Write-Json([string]$Path, $Value) { Write-Text $Path (ConvertTo-Json -InputObject $Value -Depth 10) }

try {
    $null = [IO.Directory]::CreateDirectory($jsonDir)
    $maxToken = [uint64]::MaxValue.ToString([Globalization.CultureInfo]::InvariantCulture)
    $metadata = @'
  "version": "0031",
  "upurl": "https:\/\/example.invalid\/app.zip",
  "uphash": "synthetic-app-hash",
  "opurl": "https://example.invalid/openp2p.zip",
  "ophash": "synthetic-core-hash",
  "eturl": "https://example.invalid/easytier.zip",
  "ethash": "synthetic-et-hash",
  "other": {"when":"2025-01-01T09:00:00+02:00", "precision":0.1234567890123456789012345678901234, "extra":[null, true, {"a/b":"x"}]}
'@
    $source = @'
{
  "servers": [
    {"ServerHost":"OLD.Example.INVALID", "ServerName":"Spare", "Token":"0007"},
    {"ServerHost":"PriMArY.Example.INVALID.", "ServerName":"主节点", "Token":MAX_TOKEN}
  ],
  "presets": [{"name":"Local game", "note":"path\/to\\room", "tunnel":[{"Sport":25565,"Cport":0,"type":"TCP"}]}],
  "uplog": "迁移说明\r\n# Text, not rendered",
METADATA
}
'@
    $source = $source.Replace('MAX_TOKEN', $maxToken).Replace('METADATA', $metadata)
    Write-Text $updatePath '{ "updateMarker": "do not edit" }'
    Write-Text $noticePath '{ "noticeMarker": "do not edit" }'
    $updateHash = Get-Hash $updatePath
    $noticeHash = Get-Hash $noticePath

    Write-Text $legacyPath ($source.Replace('"Cport":0', '"Cport":65536'))
    Assert-Rejected { & $sync @argsForSync -Bootstrap } '.cPort must be an integer'
    Assert-True (-not (Test-Path -LiteralPath $nodesPath, $presetsPath, (Split-Path -Parent $releasePath) | Where-Object { $_ })) 'invalid bootstrap did not write partial assets'
    Write-Text $legacyPath $source
    $before = Get-Hash $legacyPath
    Assert-Rejected { & $sync @argsForSync } 'Required path is missing'
    & $sync @argsForSync -Bootstrap -WhatIf
    Assert-True (-not (Test-Path -LiteralPath $nodesPath, $presetsPath, (Split-Path -Parent $releasePath) | Where-Object { $_ })) 'preview did not create split files or directories'
    & $sync @argsForSync -Bootstrap
    Assert-True ((Get-Hash $legacyPath) -ceq $before) 'bootstrap left legacy preset byte-for-byte unchanged'
    $nodes = Read-Json $nodesPath
    $presets = Read-Json $presetsPath
    Assert-True ($nodes.schemaVersion -eq 1 -and $nodes.nodes.Count -eq 2 -and $nodes.defaultNodeId -ceq 'primary.example.invalid') 'bootstrap schema, normalized host ID, and default current node'
    Assert-True ($nodes.nodes[0].core -ceq 'legacy' -and $nodes.nodes[1].core -ceq 'current' -and $nodes.nodes[1].name -ceq '主节点') 'legacy labels map to cores'
    Assert-True ($nodes.nodes[1].token -is [string] -and $nodes.nodes[1].token -ceq $maxToken -and $nodes.nodes[0].token -ceq '0007') 'unsigned tokens copied as exact decimal strings'
    Assert-True ($presets.schemaVersion -eq 1 -and $presets.presets -is [array] -and $presets.presets[0].tunnel -is [array]) 'one-element catalog and tunnel arrays'
    Assert-True ($presets.presets[0].note -ceq 'path/to\room' -and $presets.presets[0].tunnel[0].sPort -eq 25565 -and $presets.presets[0].tunnel[0].cPort -eq 0 -and $presets.presets[0].tunnel[0].type -ceq 'tcp') 'legacy port keys, escape sequences, protocol normalization, and zero port sentinel'
    Assert-True ((Read-Text $releasePath) -ceq "迁移说明`r`n# Text, not rendered") 'release notes use the requested PVN and preserve literal text'
    Write-Text $otherRelease 'Another PVN, do not edit'
    $otherHash = Get-Hash $otherRelease

    & $sync @argsForSync
    $legacy = Read-Json $legacyPath
    Assert-True ((Read-Text $legacyPath).Contains($metadata)) 'round trip kept unrelated metadata as source text'
    Assert-True ($legacy.servers[1].ServerName -ceq '主节点' -and $legacy.servers[1].Token -ceq $maxToken -and $legacy.servers[0].ServerName -ceq 'Spare') 'round trip kept legacy node semantics and token precision'
    Assert-True ($legacy.presets[0].tunnel[0].type -ceq 'tcp' -and $legacy.uplog -ceq (Read-Text $releasePath)) 'round trip projected templates and release text'

    $primary = $nodes.nodes[1]
    $primary.name = 'Renamed public node'
    $primary.host = 'moved.example.invalid'
    $nodes.nodes = @(
        [pscustomobject]@{ id = 'extra'; name = 'Extra'; host = 'extra.example.invalid'; token = '0'; core = 'current' }
        $nodes.nodes[0]
        [pscustomobject]@{ id = 'dup'; name = 'Spare'; host = 'dup.example.invalid'; token = '1'; core = 'legacy' }
        [pscustomobject]@{ id = 'kept-suffix'; name = 'Spare (2)'; host = 'suffix.example.invalid'; token = '2'; core = 'legacy' }
        [pscustomobject]@{ id = 'reserved'; name = '主节点'; host = 'reserved.example.invalid'; token = '3'; core = 'legacy' }
        $primary
    )
    Write-Json $nodesPath $nodes
    Write-Text $releasePath "# Updated text`n  Keep leading spaces.`n"
    $nodeHash = Get-Hash $nodesPath
    $releaseHash = Get-Hash $releasePath
    Remove-Item -LiteralPath $presetsPath
    & $sync @argsForSync -Bootstrap
    Assert-True ((Get-Hash $nodesPath) -ceq $nodeHash -and (Get-Hash $releasePath) -ceq $releaseHash) 'partial bootstrap preserves existing split assets'
    $presetHash = Get-Hash $presetsPath
    & $sync @argsForSync -Bootstrap
    Assert-True ((Get-Hash $presetsPath) -ceq $presetHash) 'repeated bootstrap preserves the template asset'

    $warnings = (& $sync @argsForSync 3>&1) -join "`n"
    $legacy = Read-Json $legacyPath
    $selected = @($legacy.servers | Where-Object { $_.ServerName -ceq '主节点' })
    Assert-True ($selected.Count -eq 1 -and $selected[0].ServerHost -ceq $primary.host -and $selected[0].Token -ceq $maxToken) 'choose the default current node even when another current appears first'
    Assert-True ($legacy.servers.Count -eq 5 -and $warnings.Contains('Omitted 1 additional current-core node')) 'omit and report additional current nodes'
    Assert-True (($legacy.servers.ServerName -join ',') -ceq 'Spare,Spare (3),Spare (2),主节点 (2),主节点') 'keep legacy names where possible and avoid reserved names and suffix collisions'
    Assert-True ($legacy.uplog -ceq (Read-Text $releasePath) -and (Read-Text $legacyPath).Contains($metadata)) 'only the requested PVN text is projected and all unrelated metadata stays intact'
    Assert-True ((Get-Hash $nodesPath) -ceq $nodeHash -and $primary.id -ceq 'primary.example.invalid' -and (Get-Hash $presetsPath) -ceq $presetHash -and (Get-Hash $releasePath) -ceq $releaseHash) 'projection does not change the split catalogs, stable IDs, or release'

    $nodes.defaultNodeId = $nodes.nodes[1].id
    Write-Json $nodesPath $nodes
    & $sync @argsForSync -WarningAction SilentlyContinue
    $legacy = Read-Json $legacyPath
    $selected = @($legacy.servers | Where-Object { $_.ServerName -ceq '主节点' })
    Assert-True ($selected.Count -eq 1 -and $selected[0].ServerHost -ceq 'extra.example.invalid') 'choose the first current node when default is legacy'

    $legacyHash = Get-Hash $legacyPath
    $validNodes = Read-Text $nodesPath
    $cases = @(
        @{ Old = '"extra"'; New = '"Not A Valid ID"'; Error = '.id must be unique' }
        @{ Old = '"extra"'; New = '"old.example.invalid"'; Error = '.id must be unique' }
        @{ Old = '"defaultNodeId"'; New = '"unusedDefault"'; Error = '.defaultNodeId must be a JSON string' }
        @{ Old = '"current"'; New = '"other"'; Error = '.core must be current or legacy' }
        @{ Old = '"0"'; New = '0'; Error = '.token must be an unsigned 64-bit decimal string' }
        @{ Old = '"0"'; New = '"18446744073709551616"'; Error = '.token must be an unsigned 64-bit decimal string' }
    )
    foreach ($case in $cases) {
        Write-Text $nodesPath ($validNodes.Replace($case.Old, $case.New))
        Assert-Rejected { & $sync @argsForSync } $case.Error
        Assert-True ((Get-Hash $legacyPath) -ceq $legacyHash) 'invalid nodes must not modify legacy preset'
    }
    Write-Text $nodesPath $validNodes
    Write-Text $presetsPath '{"schemaVersion":2,"presets":[]}'
    Assert-Rejected { & $sync @argsForSync } '.schemaVersion must be 1'
    Assert-True ((Get-Hash $legacyPath) -ceq $legacyHash) 'invalid template schema must not modify legacy preset'
    Assert-True ((Get-Hash $updatePath) -ceq $updateHash -and (Get-Hash $noticePath) -ceq $noticeHash -and (Get-Hash $otherRelease) -ceq $otherHash) 'notice, update and other release were never modified'

    Write-Output 'Remote config sync tests passed.'
} finally {
    if ([IO.Directory]::Exists($root)) { Remove-Item -LiteralPath $root -Recurse -Force }
}
