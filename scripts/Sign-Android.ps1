#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$UnsignedApk,
    [Parameter(Mandatory)][string]$SignedApk,
    [Parameter(Mandatory)][string]$BuildTools
)

$ErrorActionPreference = 'Stop'
$signer = Join-Path $BuildTools 'apksigner.bat'
foreach ($name in 'ANDROID_KEYSTORE_BASE64','ANDROID_STORE_PASSWORD','ANDROID_KEY_ALIAS','ANDROID_KEY_PASSWORD') {
    if (![Environment]::GetEnvironmentVariable($name)) { throw "Missing $name" }
}
$keyStore = Join-Path $env:RUNNER_TEMP ([IO.Path]::GetRandomFileName())
try {
    [IO.File]::WriteAllBytes($keyStore, [Convert]::FromBase64String($env:ANDROID_KEYSTORE_BASE64))
    Remove-Item Env:ANDROID_KEYSTORE_BASE64
    & $signer sign --ks $keyStore --ks-key-alias $env:ANDROID_KEY_ALIAS `
        --ks-pass env:ANDROID_STORE_PASSWORD --key-pass env:ANDROID_KEY_PASSWORD `
        --out $SignedApk $UnsignedApk
    if ($LASTEXITCODE) { throw 'Android signing failed' }
    & $signer verify --verbose --print-certs $SignedApk
    if ($LASTEXITCODE) { throw 'Android signature verification failed' }
} finally {
    Remove-Item -LiteralPath $keyStore -Force -ErrorAction SilentlyContinue
}
