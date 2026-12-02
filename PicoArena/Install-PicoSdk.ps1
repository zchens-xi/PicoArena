param(
    [string]$Archive
)

$ErrorActionPreference = 'Stop'
$packageName = 'com.unity.xr.picoxr'
$expectedVersion = '3.4.0'
$expectedHash = 'E31A8C97C9993DFB98FA6A6ABE2E3187D26B03A74D6246B41671F95021CAB4A1'
$downloadUrl = 'https://sdk.picovr.com/developer-platform/sdk/PICO%20Unity%20Integration%20SDK-3.4.0-20260226.zip'
$packagesPath = Join-Path $PSScriptRoot 'Packages'
$destination = Join-Path $packagesPath $packageName

function Confirm-PicoPackage([string]$PackagePath) {
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $PackagePath 'package.json') | ConvertFrom-Json
    $manager = Join-Path $PackagePath 'Runtime\Scripts\PXR_Manager.cs'
    if ($manifest.name -ne $packageName -or $manifest.version -ne $expectedVersion -or
        !(Test-Path -LiteralPath $manager -PathType Leaf)) {
        throw "Expected a complete PICO Unity Integration SDK $expectedVersion at $PackagePath."
    }
}

if (Test-Path -LiteralPath $destination) {
    Confirm-PicoPackage $destination
    Write-Output "PICO SDK $expectedVersion is already installed at $destination"
    return
}

$tempRoot = Join-Path $PSScriptRoot 'Temp'
$null = New-Item -ItemType Directory -Path $tempRoot -Force
$staging = Join-Path $tempRoot ('PicoSdk-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $staging

try {
    if (!$Archive) {
        $Archive = Join-Path $staging 'PicoSdk.zip'
        curl.exe --fail --location --retry 2 --connect-timeout 15 --silent --show-error --output $Archive $downloadUrl
        if ($LASTEXITCODE -ne 0) { throw "PICO SDK download failed with curl exit code $LASTEXITCODE." }
    }

    $source = (Resolve-Path -LiteralPath $Archive).ProviderPath
    if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $expectedHash) {
        throw "The ZIP does not match the official PICO SDK $expectedVersion archive."
    }

    $payload = Join-Path $staging 'Package'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($source, $payload)
    Confirm-PicoPackage $payload
    [IO.Directory]::Move($payload, $destination)
    Write-Output "Installed PICO SDK $expectedVersion at $destination"
}
finally {
    $resolved = (Resolve-Path -LiteralPath $staging).ProviderPath
    if ($resolved -eq $staging -and (Split-Path -Parent $resolved) -eq $tempRoot) {
        Remove-Item -LiteralPath $resolved -Recurse
    }
}
