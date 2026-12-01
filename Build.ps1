param(
    [string]$Sdk = (Join-Path $PSScriptRoot '.research/scs/scs_sdk_1_12/include'),
    [switch]$SelfContained,
    [string]$Version = '1.0.0'
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vcvars = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'VC\Auxiliary\Build\vcvars64.bat' | Select-Object -First 1
if (!$vcvars) { throw 'MSVC x64 build tools are required' }
if (!(Test-Path -LiteralPath (Join-Path $Sdk 'scssdk_telemetry.h'))) { throw 'Pass -Sdk with the SCS Telemetry SDK include directory' }
$Sdk = (Resolve-Path -LiteralPath $Sdk).Path
$out = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force $out | Out-Null
$native = Join-Path $PSScriptRoot 'telemetry/plugin.cpp'
$obj = Join-Path $out 'plugin.obj'
$dll = Join-Path $out 'haptic_ets2.dll'
$lib = Join-Path $out "haptic_ets2.lib"
$batch = Join-Path $out 'build-native.cmd'
@('@echo off', "call `"$vcvars`" >nul", 'if errorlevel 1 exit /b 1', "cl /nologo /std:c++17 /O2 /W4 /LD /MT /I`"$Sdk`" /Fo`"$obj`" `"$native`" /link /OUT:`"$dll`" /IMPLIB:`"$lib`" /EXPORT:scs_telemetry_init /EXPORT:scs_telemetry_shutdown ws2_32.lib") | Set-Content -LiteralPath $batch -Encoding ascii
& $batch
if ($LASTEXITCODE) { throw 'Telemetry build failed' }
foreach ($name in 'build-native.cmd','plugin.obj','haptic_ets2.lib','haptic_ets2.exp') {
    $file = Join-Path $out $name
    if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
}
$publicKey = Join-Path $PSScriptRoot 'app/update-public.pem'
dotnet publish app -p:Version=$Version -p:UpdatePublicKey=$publicKey -c Release -r win-x64 --self-contained ($SelfContained.IsPresent.ToString().ToLowerInvariant()) -p:PublishSingleFile=true -o $out
if ($LASTEXITCODE) { throw 'Application build failed' }