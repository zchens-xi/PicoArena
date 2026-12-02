param(
    [string]$Player = (Join-Path $PSScriptRoot 'Builds\Windows\PicoArena.exe')
)

$ErrorActionPreference = 'Stop'
$Player = (Resolve-Path -LiteralPath $Player).ProviderPath
$logs = Join-Path $PSScriptRoot 'Logs\Multiplayer'
$null = New-Item -ItemType Directory -Path $logs -Force
$runId = [guid]::NewGuid().ToString('N')
$hostLog = Join-Path $logs "$runId-host.log"
$guestLog = Join-Path $logs "$runId-guest.log"

$socket = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
try {
    $socket.Start()
    $port = $socket.LocalEndpoint.Port
} finally {
    $socket.Stop()
}

function Start-Peer([string]$Role, [string]$Log) {
    $arguments = @('-batchmode', '-nographics', '-logFile', ('"{0}"' -f $Log), '-arena-link-check', $Role, $port)
    Start-Process -FilePath $Player -ArgumentList $arguments -WorkingDirectory (Split-Path -Parent $Player) -WindowStyle Hidden -PassThru
}

$hostPeer = $null
$guestPeer = $null
try {
    $hostPeer = Start-Peer 'host' $hostLog
    $guestPeer = Start-Peer 'guest' $guestLog
    $hostExited = $hostPeer.WaitForExit(45000)
    $guestExited = $guestPeer.WaitForExit(1000)
    foreach ($log in @($hostLog, $guestLog)) {
        Select-String -LiteralPath $log -SimpleMatch '[ArenaLink]' -ErrorAction SilentlyContinue |
            Select-Object -ExpandProperty Line
    }
    if (!$hostExited -or !$guestExited -or $hostPeer.ExitCode -ne 0 -or $guestPeer.ExitCode -ne 0) {
        throw "Two-process verification failed. See $hostLog and $guestLog."
    }
    if (!(Select-String -LiteralPath $hostLog -SimpleMatch '[ArenaLink] Host passed') -or
        !(Select-String -LiteralPath $guestLog -SimpleMatch '[ArenaLink] Guest passed')) {
        throw 'A player exited without running the verification.'
    }
} finally {
    foreach ($peer in @($hostPeer, $guestPeer)) {
        if ($peer -and !$peer.HasExited) { Stop-Process -Id $peer.Id }
    }
}
