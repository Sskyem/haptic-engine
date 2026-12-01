param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.0.0',
    [string]$Notes = 'Pierwsze wydanie instalowalne. Automatyczna obsługa Bluetooth i aktualizacje w aplikacji.',
    [string]$SigningKey = (Join-Path $env:LOCALAPPDATA 'HapticEngineReleaseSigning/private.pem')
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$research = Join-Path $PSScriptRoot '.research'
$upstream = Join-Path $research 'Switch2Connect'
$runtime = Join-Path $research 'Switch2Connect-Haptic'
$pythonSource = Join-Path $runtime '.python311/tools'
$site = Join-Path $runtime '.venv/Lib/site-packages'
$revision = '39df8dbaad6bdb97dd1266384a79209a0543b798'
if ((git -C $upstream rev-parse HEAD).Trim() -ne $revision) { throw 'Nieprawidłowa wersja źródeł Switch2Connect.' }
foreach ($file in (Join-Path $pythonSource 'DLLs/_tkinter.pyd'), (Join-Path $site 'bleak/__init__.py'), $SigningKey) {
    if (!(Test-Path -LiteralPath $file)) { throw "Brak pliku wymaganego do wydania: $file" }
}

& (Join-Path $PSScriptRoot 'Build.ps1') -SelfContained -Version $Version
$stage = Join-Path $research ("package-" + [Guid]::NewGuid().ToString('N'))
$payload = Join-Path $stage 'payload'
$controller = Join-Path $payload 'controller'
New-Item -ItemType Directory -Force $controller | Out-Null
$archive = Join-Path $stage 'controller-source.zip'
git -C $upstream archive --format=zip --output=$archive $revision src drivers resources config.yaml requirements.txt LICENSE.md
if ($LASTEXITCODE) { throw 'Archiwizacja Switch2Connect nie powiodła się' }
Expand-Archive -LiteralPath $archive -DestinationPath $controller
& (Join-Path $PSScriptRoot 'bridge/Patch-Headless.ps1') -Root $controller
$python = Join-Path $controller 'python'
Copy-Item -LiteralPath $pythonSource -Destination $python -Recurse
Copy-Item -Path (Join-Path $site '*') -Destination (Join-Path $python 'Lib/site-packages') -Recurse -Force
Get-ChildItem -LiteralPath $python -Recurse -File | Where-Object { $_.Extension -eq '.pyc' -or $_.Name -eq 'direct_url.json' } |
    ForEach-Object { Remove-Item -LiteralPath $_.FullName }
Copy-Item -LiteralPath 'dist/HapticEngine.exe','dist/haptic_ets2.dll' -Destination $payload
$verify = Start-Process -FilePath (Join-Path $payload 'HapticEngine.exe') -ArgumentList '--health-check' -Wait -PassThru -WindowStyle Hidden
if ($verify.ExitCode) { throw 'Test komponentu Bluetooth w pakiecie nie powiódł się' }

$stub = Join-Path $stage 'stub'
dotnet publish setup -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o $stub
if ($LASTEXITCODE) { throw 'Kompilacja instalatora nie powiodła się' }
$zip = Join-Path $stage 'payload.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip, [IO.Compression.CompressionLevel]::Fastest, $false)
$out = Join-Path $PSScriptRoot "dist/releases/$Version"
New-Item -ItemType Directory -Force $out | Out-Null
$installer = Join-Path $out 'HapticEngineSetup.exe'
Copy-Item -LiteralPath (Join-Path $stub 'Setup.exe') -Destination $installer -Force
$stream = [IO.File]::Open($installer, [IO.FileMode]::Append)
try {
    $payloadStream = [IO.File]::OpenRead($zip)
    try {
        $payloadStream.CopyTo($stream)
        $trailer = [IO.BinaryWriter]::new($stream)
        $trailer.Write([long]$payloadStream.Length)
        $trailer.Write([long]0x48455041434B3031)
        $trailer.Flush()
    } finally { $payloadStream.Dispose() }
} finally { $stream.Dispose() }

$manifest = Join-Path $out 'update.json'
$json = [ordered]@{
    Version = $Version
    Url = "https://github.com/Sskyem/haptic-engine/releases/download/v$Version/HapticEngineSetup.exe"
    Sha256 = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
    Notes = $Notes
} | ConvertTo-Json
[IO.File]::WriteAllText($manifest, $json)
$rsa = [Security.Cryptography.RSA]::Create()
try {
    $rsa.ImportFromPem([IO.File]::ReadAllText($SigningKey))
    $public = [Security.Cryptography.RSA]::Create()
    try {
        $public.ImportFromPem([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'app/update-public.pem')))
        $sig = $rsa.SignData([IO.File]::ReadAllBytes($manifest), [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        if (!$public.VerifyData([IO.File]::ReadAllBytes($manifest), $sig, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)) {
            throw 'Klucz wydawniczy nie pasuje do klucza aplikacji'
        }
        [IO.File]::WriteAllBytes((Join-Path $out 'update.sig'), $sig)
    } finally { $public.Dispose() }
} finally { $rsa.Dispose() }
Write-Output $out