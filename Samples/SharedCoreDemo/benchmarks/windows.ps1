param([switch]$Burst)
$ErrorActionPreference = 'Stop'
$folder = Join-Path $PSScriptRoot '../dotnative-app/artifacts/publish/win-x64/SharedCoreDemo'
$exe = Join-Path $folder 'SharedCoreDemo.exe'
$log = Join-Path $folder 'queue.log'
$previous = $env:COVE_MEASURE
$env:COVE_MEASURE = if ($Burst) { '1' } else { '0' }
try {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $app = Start-Process -FilePath $exe -PassThru
    while ($app.MainWindowHandle -eq 0) {
        if ($app.HasExited -or $clock.Elapsed.TotalSeconds -gt 30) { throw 'No main window' }
        Start-Sleep -Milliseconds 5
        $app.Refresh()
    }
    "Window available at $($clock.ElapsedMilliseconds) ms"
    Start-Sleep -Seconds 2
    $app.Refresh()
    "Idle working set $($app.WorkingSet64) bytes"
    if ($Burst) {
        Start-Sleep -Seconds 7
        $app.Refresh()
        "Post-burst working set $($app.WorkingSet64) bytes"
        if ((Get-Item $log).LastWriteTime -lt $app.StartTime) { throw 'Missing fresh queue data' }
        Get-Content $log
    }
} finally {
    if ($app -and !$app.HasExited) { [void]$app.CloseMainWindow(); [void]$app.WaitForExit(5000) }
    $env:COVE_MEASURE = $previous
}
