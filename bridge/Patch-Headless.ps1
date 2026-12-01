param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path -LiteralPath $Root).Path
$controller = Join-Path $Root 'src/controller.py'
$code = [IO.File]::ReadAllText($controller).Replace("`r`n", "`n")
if (!$code.Contains('haptic_engine_bridge.register(self)')) {
    $start = "    def _rumble_scheduler_loop(self):`n"
    $tick = "        self.last_rumble_time = current_time`n`n        # Cache for diagnostics"
    if (!$code.Contains($start) -or !$code.Contains($tick)) { throw 'Scheduler hook points absent' }
    $code = $code.Replace($start, "    def _rumble_scheduler_loop(self):`n        import haptic_engine_bridge`n        haptic_engine_bridge.register(self)`n")
    $code = $code.Replace($tick, "        self.last_rumble_time = current_time`n        import haptic_engine_bridge`n        if haptic_engine_bridge.tick(self, VibrationData, current_time):`n            return`n`n        # Cache for diagnostics")
    [IO.File]::WriteAllText($controller, $code)
}
$config = Join-Path $Root 'src/config.py'
$code = [IO.File]::ReadAllText($config)
$old = "        local_config = os.path.join(base_dir, 'config.yaml')"
if ($code.Contains($old)) {
    $code = $code.Replace($old, '        local_config = os.environ.get("HAPTIC_ENGINE_CONFIG") or os.path.join(base_dir, "config.yaml")')
    [IO.File]::WriteAllText($config, $code)
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'headless.py'), (Join-Path $PSScriptRoot 'haptic_engine_bridge.py') -Destination (Join-Path $Root 'src') -Force