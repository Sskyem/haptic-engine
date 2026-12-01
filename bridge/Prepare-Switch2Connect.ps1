param([Parameter(Mandatory)][string]$Source)
$ErrorActionPreference = 'Stop'
$revision = '39df8dbaad6bdb97dd1266384a79209a0543b798'
$sourceRoot = (Resolve-Path -LiteralPath $Source).Path
if ((git -C $sourceRoot rev-parse HEAD).Trim() -ne $revision) { throw "Required Switch2Connect commit $revision" }
$destination = Join-Path (Split-Path $PSScriptRoot) '.research/Switch2Connect-Haptic'
if (Test-Path -LiteralPath $destination) { throw "Separate checkout already exists at $destination" }
$archive = "$destination.zip"
git -C $sourceRoot archive --format=zip --output=$archive $revision
if ($LASTEXITCODE) { throw 'Archive failed' }
Expand-Archive -LiteralPath $archive -DestinationPath $destination
Remove-Item -LiteralPath $archive
$path = Join-Path $destination 'src/controller.py'
$code = [IO.File]::ReadAllText($path).Replace("`r`n", "`n")
$start = "    def _rumble_scheduler_loop(self):`n"
$tick = "        self.last_rumble_time = current_time`n`n        # Cache for diagnostics"
if (!$code.Contains($start) -or !$code.Contains($tick)) { throw 'Scheduler hook points absent' }
$code = $code.Replace($start, "    def _rumble_scheduler_loop(self):`n        import haptic_engine_bridge`n        haptic_engine_bridge.register(self)`n")
$code = $code.Replace($tick, "        self.last_rumble_time = current_time`n        import haptic_engine_bridge`n        if haptic_engine_bridge.tick(self, VibrationData, current_time):`n            return`n`n        # Cache for diagnostics")
[IO.File]::WriteAllText($path, $code)
$gui = Join-Path $destination 'src/gui.py'
$guiCode = [IO.File]::ReadAllText($gui).Replace("`r`n", "`n")
$launch = "    win = ControllerWindow()`n    win.init_interface(); win.start()"
if (!$guiCode.Contains($launch)) { throw 'Launcher hook point absent' }
$guiCode = $guiCode.Replace($launch, "    from controller import PRO_CONTROLLER2_PID`n    import haptic_engine_bridge`n    haptic_engine_bridge.start(PRO_CONTROLLER2_PID)`n$launch")
[IO.File]::WriteAllText($gui, $guiCode)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'haptic_engine_bridge.py') -Destination (Join-Path $destination 'src')
@('@echo off', 'cd /d "%~dp0"', 'set HAPTIC_ENGINE_BRIDGE=1', 'if exist .venv\Scripts\python.exe (', '  .venv\Scripts\python.exe src\gui.py', ') else (', '  py -3.11 src\gui.py', ')', 'if errorlevel 1 pause') | Set-Content -LiteralPath (Join-Path $destination 'Run Haptic Bridge.cmd')
Write-Output $destination