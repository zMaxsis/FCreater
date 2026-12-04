param(
    [string]$SdkPath,
    [string]$SdkVersion = '10.0.26100.0'
)
$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$install = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$install) { throw 'Install the Visual Studio C++ desktop workload.' }
$compiler = Get-ChildItem (Join-Path $install 'VC\Tools\MSVC') -Directory |
    Sort-Object Name -Descending | Select-Object -First 1
if (!$SdkPath) {
    $SdkPath = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots' -ErrorAction SilentlyContinue).KitsRoot10
}
if (!$SdkPath) { throw 'Install the Windows SDK or pass -SdkPath.' }
$headers = Join-Path $SdkPath "Include\$SdkVersion"
if (!(Test-Path (Join-Path $headers 'um\d2d1.h'))) { throw 'The selected Windows SDK headers are missing.' }
$systemLib = Join-Path $SdkPath "Lib\$SdkVersion\um\x64"
$ucrtLib = Join-Path $SdkPath "Lib\$SdkVersion\ucrt\x64"
if (!(Test-Path $systemLib)) { $systemLib = Join-Path $SdkPath 'um\x64' }
if (!(Test-Path $ucrtLib)) { $ucrtLib = Join-Path $SdkPath 'ucrt\x64' }
if (!(Test-Path (Join-Path $systemLib 'd2d1.lib')) -or !(Test-Path (Join-Path $ucrtLib 'ucrt.lib'))) {
    throw 'The selected Windows SDK libraries are missing.'
}
$inc = $env:INCLUDE
$lib = $env:LIB
$nativeOut = Join-Path $PSScriptRoot 'FCreater\obj\Native'
New-Item $nativeOut -ItemType Directory -Force | Out-Null
Push-Location $nativeOut
try {
    $env:INCLUDE = "$($compiler.FullName)\include;$headers\ucrt;$headers\um;$headers\shared;$headers\winrt"
    $env:LIB = "$($compiler.FullName)\lib\x64;$systemLib;$ucrtLib"
    $source = Join-Path $PSScriptRoot 'FCreater\Native\GpuRenderer.cpp'
    $dll = Join-Path $PSScriptRoot 'FCreater\Dependencies\FCreater.Gpu.dll'
    & (Join-Path $compiler.FullName 'bin\Hostx64\x64\cl.exe') /nologo /LD /MT /O2 /EHsc $source /link "/OUT:$dll" d2d1.lib user32.lib d3d11.lib d3d12.lib dxgi.lib
    if ($LASTEXITCODE) { throw "C++ build failed ($LASTEXITCODE)." }
}
finally {
    Pop-Location
    $env:INCLUDE = $inc
    $env:LIB = $lib
}
