$ErrorActionPreference = 'Stop'
$root = Join-Path (Split-Path $PSScriptRoot) '.research/Switch2Connect-Haptic'
Push-Location -LiteralPath $root
try {
    $python = Join-Path $root '.venv/Scripts/python.exe'
    if (!(Test-Path -LiteralPath $python)) { throw 'Create the Python 3.11 .venv in the Switch2Connect-Haptic directory first.' }
    $archive = Join-Path $root 'vgamepad-0.1.0.tar.gz'
    $meta = Invoke-RestMethod 'https://pypi.org/pypi/vgamepad/0.1.0/json'
    $artifact = $meta.urls | Where-Object packagetype -eq sdist | Select-Object -First 1
    Invoke-WebRequest -Uri $artifact.url -OutFile $archive
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $artifact.digests.sha256) { throw 'vgamepad checksum mismatch' }
    tar -xf $archive
    if ($LASTEXITCODE) { throw 'vgamepad extraction failed' }
    $setupPath = Join-Path $root 'vgamepad-0.1.0/setup.py'
    $setup = [IO.File]::ReadAllText($setupPath)
    $start = $setup.IndexOf('if is_windows:')
    $end = if ($start -ge 0) { $setup.IndexOf('with open("README.md"', $start) } else { -1 }
    if ($end -le $start -or !$setup.Substring($start, $end - $start).Contains("['msiexec'")) {
        throw 'Unexpected vgamepad 0.1.0 setup file'
    }
    [IO.File]::WriteAllText($setupPath, $setup.Remove($start, $end - $start))
    (Get-Content requirements.txt) -replace '^vgamepad==0\.1\.0$', './vgamepad-0.1.0' | Set-Content requirements-haptic.txt
    & $python -m pip install --disable-pip-version-check -r requirements-haptic.txt
    if ($LASTEXITCODE) { throw 'Switch2Connect Python dependencies could not be installed' }
}
finally { Pop-Location }
