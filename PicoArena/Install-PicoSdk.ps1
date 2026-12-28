param(
    [string]$Archive
)

$ErrorActionPreference = 'Stop'
$packageName = 'com.unity.xr.picoxr'
$sdkBranch = '3.1.0'
$expectedVersion = '3.1.2'
$repositoryUrl = 'https://github.com/Pico-Developer/PICO-Unity-Integration-SDK.git'
$packagesPath = Join-Path $PSScriptRoot 'Packages'
$destination = Join-Path $packagesPath $packageName

function Confirm-PicoPackage([string]$PackagePath) {
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $PackagePath 'package.json') | ConvertFrom-Json
    $manager = Join-Path $PackagePath 'Runtime\Scripts\PXR_Manager.cs'
    $mixedReality = Join-Path $PackagePath 'Runtime\Scripts\Features\PXR_MixedReality.cs'
    if ($manifest.name -ne $packageName -or $manifest.version -ne $expectedVersion -or
        !(Test-Path -LiteralPath $manager -PathType Leaf) -or
        !(Test-Path -LiteralPath $mixedReality -PathType Leaf)) {
        throw "Expected the PICO Unity Integration SDK $sdkBranch (package $expectedVersion) at $PackagePath."
    }
}

if (Test-Path -LiteralPath $destination) {
    Confirm-PicoPackage $destination
    Write-Output "PICO SDK $sdkBranch (package $expectedVersion) is already installed at $destination"
    return
}

$tempRoot = Join-Path $PSScriptRoot 'Temp'
$null = New-Item -ItemType Directory -Path $tempRoot -Force
$staging = Join-Path $tempRoot ('PicoSdk-' + [guid]::NewGuid().ToString('N'))

try {
    if ($Archive) {
        throw "SDK $sdkBranch is installed from the official Git branch; -Archive is not supported."
    }

    git clone --depth 1 --filter=blob:none --sparse --branch $sdkBranch $repositoryUrl $staging
    if ($LASTEXITCODE -ne 0) { throw "PICO SDK $sdkBranch clone failed with git exit code $LASTEXITCODE." }
    git -C $staging sparse-checkout set Assets Editor Enterprise Platform Runtime SpatialAudio
    if ($LASTEXITCODE -ne 0) { throw "PICO SDK $sdkBranch sparse checkout failed with git exit code $LASTEXITCODE." }

    $null = New-Item -ItemType Directory -Path $packagesPath -Force
    [IO.Directory]::Move($staging, $destination)
    Confirm-PicoPackage $destination
    Remove-Item -LiteralPath (Join-Path $destination '.git') -Recurse -Force
    Write-Output "Installed PICO SDK $sdkBranch (package $expectedVersion) at $destination"
}
finally {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}
