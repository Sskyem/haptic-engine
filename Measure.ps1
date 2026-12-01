param([int]$Seconds = 20)
$ErrorActionPreference = 'Stop'
if (Get-Process HapticEngine -ErrorAction SilentlyContinue) { throw 'Close the running Haptic Engine before measuring.' }
$file = Join-Path $PSScriptRoot 'dist/HapticEngine.exe'
$process = Start-Process -FilePath $file -ArgumentList '--measure' -PassThru -WindowStyle Hidden
try {
    Start-Sleep -Seconds 3
    $process.Refresh()
    if ($process.HasExited) { throw "Application exited early with code $($process.ExitCode)" }
    $startCpu = $process.TotalProcessorTime
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Seconds $Seconds
    $process.Refresh()
    [pscustomobject]@{
        Seconds = [math]::Round($elapsed.Elapsed.TotalSeconds, 2)
        LogicalProcessors = [Environment]::ProcessorCount
        CpuPercentOfMachine = [math]::Round(100 * ($process.TotalProcessorTime - $startCpu).TotalSeconds / $elapsed.Elapsed.TotalSeconds / [Environment]::ProcessorCount, 4)
        WorkingSetMiB = [math]::Round($process.WorkingSet64 / 1MB, 2)
        PrivateMiB = [math]::Round($process.PrivateMemorySize64 / 1MB, 2)
    }
}
finally {
    if (!$process.HasExited) {
        $null = $process.CloseMainWindow()
        if (!$process.WaitForExit(1500)) { $process.Kill() }
    }
}