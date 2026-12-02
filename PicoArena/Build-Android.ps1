param(
    [string]$UnityEditor = 'D:\soft\2022.3.62f3c1\Editor\Unity.exe'
)

$ErrorActionPreference = 'Stop'
$UnityEditor = (Resolve-Path -LiteralPath $UnityEditor).ProviderPath
$projectPath = $PSScriptRoot
$androidPlayer = Join-Path (Split-Path -Parent $UnityEditor) 'Data\PlaybackEngines\AndroidPlayer'
foreach ($component in @('NDK\source.properties', 'OpenJDK\bin\java.exe', 'SDK\platforms\android-34\android.jar')) {
    if (!(Test-Path -LiteralPath (Join-Path $androidPlayer $component) -PathType Leaf)) {
        throw "Unity Android component is missing: $component. Install Android Build Support and its child modules in Unity Hub."
    }
}

$logDirectory = Join-Path $projectPath 'Logs'
$null = New-Item -ItemType Directory -Path $logDirectory -Force
$log = Join-Path $logDirectory 'Build-Android.log'

$buildPath = $projectPath
$junction = $null
if ($projectPath -match '[^\x00-\x7F]') {
    $junction = Join-Path ([IO.Path]::GetTempPath()) ('PicoArena-' + [guid]::NewGuid().ToString('N'))
    if ($junction -match '[^\x00-\x7F]') {
        throw 'Unity Android needs an ASCII project path. The Windows temp path also contains non-ASCII characters.'
    }
    $null = New-Item -ItemType Junction -Path $junction -Target $projectPath
    $buildPath = $junction
}

try {
    $arguments = @(
        '-batchmode',
        '-quit',
        '-nographics',
        '-projectPath', ('"{0}"' -f $buildPath),
        '-buildTarget', 'Android',
        '-executeMethod', 'PicoArena.Editor.PicoArenaSetup.BuildAndroid',
        '-logFile', ('"{0}"' -f $log)
    )
    $build = Start-Process -FilePath $UnityEditor -ArgumentList $arguments -WorkingDirectory $buildPath -WindowStyle Hidden -PassThru
    $build.WaitForExit()
}
finally {
    if ($junction) {
        [IO.Directory]::Delete($junction, $false)
    }
}

if ($build.ExitCode -ne 0) {
    Get-Content -LiteralPath $log -Tail 30 -ErrorAction SilentlyContinue
    throw "Unity exited with code $($build.ExitCode). See $log"
}

Get-Item -LiteralPath (Join-Path $projectPath 'Builds\PicoArena-MR.apk')
