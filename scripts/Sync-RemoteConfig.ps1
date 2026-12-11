#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$UrlfileRoot,
    [Parameter(Mandatory)][ValidatePattern('\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z')][string]$Version,
    [switch]$Bootstrap
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$primaryName = '主节点'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$invariant = [Globalization.CultureInfo]::InvariantCulture

# Keep source spans so we can replace exactly three legacy values without reserializing
# any metadata (numbers, date-like strings, unknown fields, etc.) on either PS version.
$jsonToken = [regex]'\G[ \t\r\n]*("(?:[^"\\\x00-\x1f]|\\(?:["\\/bfnrt]|u[0-9a-fA-F]{4}))*"|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?|true|false|null|[\[\]{}:,])'

function Read-JsonString([string]$Token) {
    return [regex]::Replace($Token.Substring(1, $Token.Length - 2), '\\(?:u[0-9a-fA-F]{4}|.)', {
        param($escape)
        if ($escape.Value -ceq '\/') { return '/' }
        return [regex]::Unescape($escape.Value)
    })
}

function Move-JsonToken($State) {
    if ($null -ne $State.Token) { $State.End = $State.Token.Index + $State.Token.Length }
    $match = $jsonToken.Match($State.Text, $State.End)
    $State.Token = if ($match.Success) { $match.Groups[1] } else { $null }
    if ($null -eq $State.Token -and $State.Text.Substring($State.End) -cnotmatch '\A[ \t\r\n]*\z') {
        throw "Invalid JSON in $($State.Label) near offset $($State.End)."
    }
}

function Take-JsonToken($State, [string]$Expected) {
    if ($null -eq $State.Token -or $State.Token.Value -cne $Expected) { return $false }
    Move-JsonToken $State
    return $true
}

function Read-JsonValue($State, [int]$Depth) {
    if ($null -eq $State.Token -or $Depth -gt 100) { throw "Incomplete or too deeply nested JSON in $($State.Label)." }
    $start = $State.Token.Index
    $token = $State.Token.Value
    Move-JsonToken $State
    switch ($token[0]) {
        '{' {
            $type = 'object'
            $value = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
            if (-not (Take-JsonToken $State '}')) {
                do {
                    if ($null -eq $State.Token -or $State.Token.Value[0] -ne '"') {
                        throw "Expected a JSON member name in $($State.Label) near offset $($State.End)."
                    }
                    $key = Read-JsonString $State.Token.Value
                    Move-JsonToken $State
                    if ($value.ContainsKey($key) -or -not (Take-JsonToken $State ':')) {
                        throw "Duplicate or invalid JSON member in $($State.Label) near offset $($State.End)."
                    }
                    $value.Add($key, (Read-JsonValue $State ($Depth + 1)))
                } while (Take-JsonToken $State ',')
                if (-not (Take-JsonToken $State '}')) { throw "Expected a JSON object to end in $($State.Label)." }
            }
        }
        '[' {
            $type = 'array'
            $items = [Collections.Generic.List[object]]::new()
            if (-not (Take-JsonToken $State ']')) {
                do { $items.Add((Read-JsonValue $State ($Depth + 1))) } while (Take-JsonToken $State ',')
                if (-not (Take-JsonToken $State ']')) { throw "Expected a JSON array to end in $($State.Label)." }
            }
            $value = $items.ToArray()
        }
        '"' { $type = 'string'; $value = Read-JsonString $token }
        'n' { $type = 'null'; $value = $null }
        { $_ -in 't', 'f' } { $type = 'boolean'; $value = $token }
        default {
            if ($token -cnotmatch '\A-?[0-9]') { throw "Unexpected JSON token in $($State.Label) near offset $start." }
            $type = 'number'
            $value = $token
        }
    }
    return @{ Type = $type; Value = $value; Start = $start; End = $State.End }
}

function Read-ConfigText([string]$Path, [string]$Label) {
    try { return [IO.File]::ReadAllText($Path, $utf8) }
    catch { throw "Could not read $Label as text." }
}

function Read-JsonFile([string]$Path, [string]$Label) {
    $state = @{ Text = Read-ConfigText $Path $Label; Label = $Label; End = 0; Token = $null }
    Move-JsonToken $state
    $root = Read-JsonValue $state 0
    if ($root.Type -cne 'object' -or $null -ne $state.Token) { throw "$Label must contain one JSON object." }
    return @{ Text = $state.Text; Root = $root; Label = $Label }
}

function Find-JsonField($Object, [string]$Name, [string]$Where) {
    if ($Object.Type -cne 'object') { throw "$Where must be a JSON object." }
    $field = $null
    foreach ($key in $Object.Value.get_Keys()) {
        if ([StringComparer]::OrdinalIgnoreCase.Equals($key, $Name)) {
            if ($null -ne $field) { throw "$Where has ambiguous '$Name' fields." }
            $field = $Object.Value[$key]
        }
    }
    return $field
}

function Get-RequiredField($Object, [string]$Name, [string]$Type, [string]$Where) {
    $field = Find-JsonField $Object $Name $Where
    if ($null -eq $field -or $field.Type -cne $Type) { throw "$Where.$Name must be a JSON $Type." }
    return ,$field.Value
}

function Assert-SchemaVersion($Document) {
    if ((Get-RequiredField $Document.Root 'schemaVersion' 'number' $Document.Label) -cne '1') {
        throw "$($Document.Label).schemaVersion must be 1."
    }
}

function Read-NodeCatalog($Document, [bool]$Legacy) {
    $arrayKey = 'nodes'; $nameKey = 'name'; $hostKey = 'host'
    if ($Legacy) { $arrayKey = 'servers'; $nameKey = 'ServerName'; $hostKey = 'ServerHost' }
    else { Assert-SchemaVersion $Document }

    $items = Get-RequiredField $Document.Root $arrayKey 'array' $Document.Label
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $nodes = [Collections.Generic.List[object]]::new()
    $firstCurrentId = ''
    for ($i = 0; $i -lt $items.Count; $i++) {
        $where = "$($Document.Label).$arrayKey[$i]"
        $item = $items[$i]
        $name = Get-RequiredField $item $nameKey 'string' $where
        $nodeHost = Get-RequiredField $item $hostKey 'string' $where
        if ([string]::IsNullOrWhiteSpace($name)) { throw "$where.$nameKey must not be blank." }
        if ([Uri]::CheckHostName($nodeHost) -notin [UriHostNameType]::Dns, [UriHostNameType]::IPv4) {
            throw "$where.$hostKey must be a DNS hostname or IPv4 address."
        }
        if ($Legacy) {
            $id = $nodeHost.TrimEnd('.').ToLowerInvariant()
            $core = if ([StringComparer]::Ordinal.Equals($name, $primaryName)) { 'current' } else { 'legacy' }
        } else {
            $id = Get-RequiredField $item 'id' 'string' $where
            $core = Get-RequiredField $item 'core' 'string' $where
        }
        if ($id -cnotmatch '\A[a-z0-9][a-z0-9_.-]{0,252}\z' -or -not $ids.Add($id)) {
            throw "$where.id must be unique and match [a-z0-9][a-z0-9_.-]{0,252}."
        }
        if ($core -cnotmatch '\A(?:current|legacy)\z') { throw "$where.core must be current or legacy." }
        $token = Find-JsonField $item 'token' $where
        [uint64]$number = 0
        if ($null -eq $token -or ($token.Type -cne 'string' -and -not ($Legacy -and $token.Type -ceq 'number')) -or
            $token.Value -cnotmatch '\A[0-9]+\z' -or
            -not [uint64]::TryParse($token.Value, [Globalization.NumberStyles]::None, $invariant, [ref]$number)) {
            throw "$where.token must be an unsigned 64-bit decimal string (legacy preset.json also permits integers)."
        }
        if ($core -ceq 'current' -and $firstCurrentId -ceq '') { $firstCurrentId = $id }
        $nodes.Add([ordered]@{ id = $id; name = $name; host = $nodeHost; token = $token.Value; core = $core })
    }

    $default = ''
    if (-not $Legacy) { $default = Get-RequiredField $Document.Root 'defaultNodeId' 'string' $Document.Label }
    elseif ($firstCurrentId) { $default = $firstCurrentId }
    elseif ($nodes.Count -gt 0) { $default = $nodes[0].id }
    if (($nodes.Count -eq 0 -and $default.Length -ne 0) -or ($nodes.Count -gt 0 -and -not $ids.Contains($default))) {
        throw "$($Document.Label).defaultNodeId must refer to a node ID (or be empty for an empty catalog)."
    }
    return [ordered]@{ schemaVersion = 1; defaultNodeId = $default; nodes = $nodes.ToArray() }
}

function Get-Port($Item, [string]$Name, [int]$Minimum, [string]$Where, [bool]$Optional) {
    $field = Find-JsonField $Item $Name $Where
    if ($null -eq $field -and $Optional) { return 0 }
    $port = 0
    if ($null -eq $field -or $field.Type -cne 'number' -or
        -not [int]::TryParse($field.Value, [Globalization.NumberStyles]::None, $invariant, [ref]$port) -or
        $port -lt $Minimum -or $port -gt 65535) {
        throw "$Where.$Name must be an integer from $Minimum to 65535."
    }
    return $port
}

function Read-TunnelCatalog($Document, [bool]$Legacy) {
    if (-not $Legacy) { Assert-SchemaVersion $Document }
    $items = Get-RequiredField $Document.Root 'presets' 'array' $Document.Label
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $presets = [Collections.Generic.List[object]]::new()
    for ($i = 0; $i -lt $items.Count; $i++) {
        $where = "$($Document.Label).presets[$i]"
        $item = $items[$i]
        $name = Get-RequiredField $item 'name' 'string' $where
        if ([string]::IsNullOrWhiteSpace($name) -or -not $names.Add($name)) { throw "$where.name must be nonblank and unique." }
        $noteField = Find-JsonField $item 'note' $where
        $note = if ($Legacy -and ($null -eq $noteField -or $noteField.Type -ceq 'null')) { '' }
                else { Get-RequiredField $item 'note' 'string' $where }
        $tunnels = Get-RequiredField $item 'tunnel' 'array' $where
        if ($tunnels.Count -eq 0) { throw "$where.tunnel must contain at least one tunnel." }
        $rows = for ($j = 0; $j -lt $tunnels.Count; $j++) {
            $entry = $tunnels[$j]
            $location = "$where.tunnel[$j]"
            $protocol = (Get-RequiredField $entry 'type' 'string' $location).ToLowerInvariant()
            if ($protocol -cnotmatch '\A(?:tcp|udp)\z') { throw "$location.type must be tcp or udp." }
            [ordered]@{
                sPort = Get-Port $entry 'sPort' 1 $location $false
                cPort = Get-Port $entry 'cPort' 0 $location $Legacy
                type = $protocol
            }
        }
        $presets.Add([ordered]@{ name = $name; note = $note; tunnel = @($rows) })
    }
    return [ordered]@{ schemaVersion = 1; presets = $presets.ToArray() }
}

function Get-LegacyServers($Catalog) {
    $primaryId = $null
    # Reserve original legacy names before generating any suffixes.
    $unavailableNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $seenNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    [void]$unavailableNames.Add($primaryName)
    [void]$seenNames.Add($primaryName)
    foreach ($node in $Catalog.nodes) {
        if ($node.core -ceq 'legacy') { [void]$unavailableNames.Add($node.name) }
        elseif ($null -eq $primaryId -or $node.id -ceq $Catalog.defaultNodeId) { $primaryId = $node.id }
    }
    $omitted = 0
    $renamed = 0
    $servers = @(foreach ($node in $Catalog.nodes) {
        $name = $node.name
        if ($node.core -ceq 'current') {
            if ($node.id -cne $primaryId) { $omitted++; continue }
            $name = $primaryName
        } elseif (-not $seenNames.Add($name)) {
            $suffix = 2
            do { $name = "$($node.name) ($suffix)"; $suffix++ } until ($unavailableNames.Add($name))
            [void]$seenNames.Add($name)
            $renamed++
        }
        [ordered]@{ ServerHost = $node.host; ServerName = $name; Token = $node.token }
    })
    if ($omitted) {
        Write-Warning "Omitted $omitted additional current-core node(s) from preset.json: old clients use the current core only for '$primaryName'. The nodes remain in nodes-v1.json."
    }
    if ($renamed) { Write-Warning "Added suffixes to $renamed reserved or duplicate legacy name(s) in preset.json only." }
    return ,$servers
}

function Update-LegacyJson($Document, $Values) {
    $text = $Document.Text
    $missing = [Collections.Generic.List[string]]::new()
    $replacements = foreach ($entry in $Values.GetEnumerator()) {
        $old = Find-JsonField $Document.Root $entry.Key $Document.Label
        $new = ConvertTo-Json -InputObject $entry.Value -Depth 8
        if ($null -eq $old) { $missing.Add("  `"$($entry.Key)`": $new") }
        else { [pscustomobject]@{ Start = $old.Start; End = $old.End; Text = $new } }
    }
    if ($missing.Count -gt 0) {
        $pos = $Document.Root.End - 1
        while ($pos -gt $Document.Root.Start + 1 -and " `t`r`n".Contains([string]$text[$pos - 1])) { $pos-- }
        $comma = if ($Document.Root.Value.get_Count() -gt 0) { ',' } else { '' }
        $text = $text.Insert($pos, "$comma`n" + ($missing -join ",`n"))
    }
    foreach ($replacement in ($replacements | Sort-Object -Property Start -Descending)) {
        $text = $text.Remove($replacement.Start, $replacement.End - $replacement.Start).Insert($replacement.Start, $replacement.Text)
    }
    return $text
}

function Test-LocalPath([string]$Path, [switch]$Directory, [switch]$Optional) {
    try { $attributes = [IO.File]::GetAttributes($Path) }
    catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
        if ($Optional) { return $false }
        throw "Required path is missing: $Path"
    }
    $isDirectory = [bool]($attributes -band [IO.FileAttributes]::Directory)
    if ($isDirectory -ne $Directory.IsPresent -or ($attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected file type or filesystem link: $Path"
    }
    return $true
}

function Write-LocalFile([string]$Path, [string]$Text, [bool]$Replace) {
    $directory = [IO.Path]::GetDirectoryName($Path)
    $null = [IO.Directory]::CreateDirectory($directory)
    $temp = [IO.Path]::Combine($directory, '.remote-config-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllText($temp, $Text, $utf8)
        if ($Replace) { [IO.File]::Replace($temp, $Path, [NullString]::Value) }
        else { [IO.File]::Move($temp, $Path) } # No overwrite, even if another process created the file.
    } finally {
        if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
    }
}

foreach ($segment in $Version.Split('.')) {
    [int]$partNumber = 0
    if (-not [int]::TryParse($segment, [Globalization.NumberStyles]::None, $invariant, [ref]$partNumber)) {
        throw "Version segment must be a non-negative 32-bit integer: '$Version'."
    }
}
if ($UrlfileRoot -match '^(?:[\\/]{2}|[a-z]+://)') { throw 'UrlfileRoot must be a local directory.' }
$root = Get-Item -LiteralPath $UrlfileRoot -Force
if ($root -isnot [IO.DirectoryInfo] -or $root.FullName -match '^[\\/]{2}') { throw 'UrlfileRoot must be a local directory.' }
$null = Test-LocalPath $root.FullName -Directory
$fileDir = Join-Path $root.FullName 'file'
$jsonDir = Join-Path $fileDir 'json'
$releaseDir = Join-Path $fileDir 'releases'
$null = Test-LocalPath $fileDir -Directory
$null = Test-LocalPath $jsonDir -Directory
$null = Test-LocalPath $releaseDir -Directory -Optional:$Bootstrap

$legacyPath = Join-Path $jsonDir 'preset.json'
$nodesPath = Join-Path $jsonDir 'nodes-v1.json'
$presetsPath = Join-Path $jsonDir 'tunnel-presets-v1.json'
$releasePath = Join-Path $releaseDir "$Version.md"
$null = Test-LocalPath $legacyPath
$haveNodes = Test-LocalPath $nodesPath -Optional:$Bootstrap
$havePresets = Test-LocalPath $presetsPath -Optional:$Bootstrap
$haveRelease = Test-LocalPath $releasePath -Optional:$Bootstrap

$legacy = Read-JsonFile $legacyPath 'preset.json'
$nodeSource = if ($haveNodes) { Read-JsonFile $nodesPath 'nodes-v1.json' } else { $legacy }
$presetSource = if ($havePresets) { Read-JsonFile $presetsPath 'tunnel-presets-v1.json' } else { $legacy }
$nodes = Read-NodeCatalog $nodeSource (-not $haveNodes)
$presets = Read-TunnelCatalog $presetSource (-not $havePresets)
$notes = if ($haveRelease) { Read-ConfigText $releasePath "$Version.md" }
         else { Get-RequiredField $legacy.Root 'uplog' 'string' $legacy.Label }
if ([string]::IsNullOrWhiteSpace($notes)) { throw 'Release notes must not be blank.' }

function Get-ReleaseVersionList([string]$ReleaseDir, [string]$CurrentVersion, [bool]$IncludeCurrent) {
    $versions = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    if ($IncludeCurrent) { [void]$versions.Add($CurrentVersion) }
    if (Test-Path -LiteralPath $ReleaseDir -PathType Container) {
        $null = Test-LocalPath $ReleaseDir -Directory
        foreach ($entry in (Get-ChildItem -LiteralPath $ReleaseDir -File -Filter '*.md' -Force)) {
            if ($entry.Name -cmatch '\A((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))\.md\z') {
                [void]$versions.Add($Matches[1])
            }
        }
    }
    $sorted = @($versions | Sort-Object -Descending -Property {
        $p = $_.Split('.')
        '{0:D10}.{1:D10}.{2:D10}' -f [int]$p[0], [int]$p[1], [int]$p[2]
    })
    return [ordered]@{ schemaVersion = 1; versions = $sorted }
}

$outputs = [ordered]@{}
$releasesIndexPath = Join-Path $jsonDir 'releases-v1.json'
if ($Bootstrap) {
    if (-not $haveNodes) { $outputs[$nodesPath] = ((ConvertTo-Json -InputObject $nodes -Depth 8) -replace "`r`n", "`n") + "`n" }
    if (-not $havePresets) { $outputs[$presetsPath] = ((ConvertTo-Json -InputObject $presets -Depth 8) -replace "`r`n", "`n") + "`n" }
    if (-not $haveRelease) { $outputs[$releasePath] = $notes }
} else {
    $projected = Update-LegacyJson $legacy ([ordered]@{
        servers = Get-LegacyServers $nodes
        presets = $presets.presets
        uplog = $notes
    })
    if (-not [StringComparer]::Ordinal.Equals($projected, $legacy.Text)) { $outputs[$legacyPath] = $projected }

    $releaseIndex = Get-ReleaseVersionList $releaseDir $Version $true
    $releaseIndexJson = ((ConvertTo-Json -InputObject $releaseIndex -Depth 4) -replace "`r`n", "`n") + "`n"
    $existingIndex = if (Test-LocalPath $releasesIndexPath -Optional) { Read-ConfigText $releasesIndexPath 'releases-v1.json' } else { $null }
    if (-not [StringComparer]::Ordinal.Equals($releaseIndexJson, $existingIndex)) {
        $outputs[$releasesIndexPath] = $releaseIndexJson
    }
}

# Validate/encode all planned content before making any filesystem changes.
foreach ($entry in $outputs.GetEnumerator()) { $null = $utf8.GetByteCount($entry.Value) }
foreach ($entry in $outputs.GetEnumerator()) {
    $action = if ($Bootstrap) { 'Create split asset' } else { 'Regenerate remote config asset' }
    if ($PSCmdlet.ShouldProcess($entry.Key, $action)) {
        $replace = (-not $Bootstrap) -and (Test-LocalPath $entry.Key -Optional)
        Write-LocalFile $entry.Key $entry.Value $replace
    }
}
