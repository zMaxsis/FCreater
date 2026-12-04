param([ValidateSet("Debug", "Release")][string]$Configuration = "Debug")
$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio Installer was not found.' }
$tool = & $vswhere -all -products '*' -property installationPath |
    ForEach-Object { Join-Path $_ 'MSBuild\Current\Bin\amd64\MSBuild.exe' } |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$tool) { throw 'MSBuild x64 was not found. Install the .NET desktop development workload.' }
& $tool (Join-Path $PSScriptRoot 'FCreater.sln') /nologo /v:minimal "/p:Configuration=$Configuration" /p:Platform=x64
exit $LASTEXITCODE
