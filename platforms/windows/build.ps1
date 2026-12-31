# Compiles Psylaunch.exe (.NET Framework 4, C# 7.3) with Visual Studio Roslyn csc.exe.
$ErrorActionPreference = "Stop"
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -property installationPath
$csc = Join-Path $vs "MSBuild\Current\Bin\Roslyn\csc.exe"
if (-not (Test-Path $csc)) { throw "Roslyn csc.exe not found" }

$fw = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319"
$refs = @("System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll") | ForEach-Object { "/reference:$fw\$_" }
$outDir = Join-Path $PSScriptRoot "out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$exe = Join-Path $outDir "Psylaunch.exe"
$manifest = Join-Path $PSScriptRoot "app.manifest"
$sources = @(
    Get-ChildItem (Join-Path $PSScriptRoot "Core\*.cs") | ForEach-Object FullName
    Get-ChildItem (Join-Path $PSScriptRoot "Shell\*.cs") | ForEach-Object FullName
)

& $csc /nologo /target:winexe /optimize+ /langversion:7.3 /warnaserror+ /platform:anycpu "/win32manifest:$manifest" "/out:$exe" @refs @sources
if ($LASTEXITCODE -ne 0) { throw "Psylaunch.exe compile failed (exit $LASTEXITCODE)" }
Write-Host "Built $exe"
