# Compiles Psylaunch Windows Core with Visual Studio Roslyn csc.exe (.NET Framework 4) and runs golden contract tests.
$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -property installationPath
$csc = Join-Path $vs "MSBuild\Current\Bin\Roslyn\csc.exe"
if (-not (Test-Path $csc)) { throw "Roslyn csc.exe not found" }

$fw = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319"
$refs = @("System.dll", "System.Core.dll") | ForEach-Object { "/reference:$fw\$_" }
$outDir = Join-Path $PSScriptRoot "out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$exe = Join-Path $outDir "PsylaunchCoreTests.exe"
$sources = @(
    Get-ChildItem (Join-Path $PSScriptRoot "Core\*.cs") | ForEach-Object FullName
    Join-Path $root "packaging\windows\setup\SetupConfig.cs"
    Join-Path $PSScriptRoot "Tests\Program.cs"
)

& $csc /nologo /target:exe /langversion:7.3 /warnaserror+ "/out:$exe" @refs @sources
if ($LASTEXITCODE -ne 0) { throw ".NET Framework 4 compile failed (exit $LASTEXITCODE)" }

& $exe
if ($LASTEXITCODE -ne 0) { throw ".NET Framework 4 golden tests failed (exit $LASTEXITCODE)" }
