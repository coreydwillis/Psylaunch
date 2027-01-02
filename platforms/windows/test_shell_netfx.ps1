# Builds Psylaunch.exe and runs Gate 2/4 CLI checks (dry-run play, UI-tree dump, Light/Dark snapshots at 100%, 150%, 200% DPI + stress fixture).
param([string]$OutputDirectory = (Join-Path $PSScriptRoot "out\parity"))
$ErrorActionPreference = "Stop"

& (Join-Path $PSScriptRoot "build.ps1")
$exe = Join-Path $PSScriptRoot "out\Psylaunch.exe"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$demo = Join-Path $root "demo-game"
$stress = Join-Path $root "tests\fixtures\stress-strings"
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

# 1. Headless --play --dry-run
$planPath = Join-Path $OutputDirectory "launch-plan-windows.json"
$p = Start-Process $exe -ArgumentList "--demo", "`"$demo`"", "--play", "--dry-run", "--launch-plan-out", "`"$planPath`"" -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "--play --dry-run failed (exit $($p.ExitCode))" }
$plan = Get-Content $planPath -Raw | ConvertFrom-Json
if ($plan.executable -ne "skyline-sample-bin") { throw "Unexpected executable: $($plan.executable)" }
if ($plan.env.SKYLINE_DEMO -ne "1") { throw "Missing SKYLINE_DEMO=1" }

# 2. Gate 2 --dump-ui-tree
$treePath = Join-Path $OutputDirectory "ui-tree-windows.json"
$p = Start-Process $exe -ArgumentList "--demo", "`"$demo`"", "--theme", "light", "--dump-ui-tree", "`"$treePath`"" -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "--dump-ui-tree failed (exit $($p.ExitCode))" }
if (-not (Test-Path $treePath)) { throw "Missing $treePath" }

$pyCmd = Get-Command python -ErrorAction SilentlyContinue
if (-not $pyCmd) { $pyCmd = Get-Command python3 -ErrorAction SilentlyContinue }
if (-not $pyCmd) { throw "Python interpreter not found" }
$py = $pyCmd.Source

# 3. Gate 4 --snapshot across Light/Dark and 100%, 150%, 200% DPI
foreach ($scaleSpec in @(@("dpi-100", "1.0"), @("dpi-150", "1.5"), @("dpi-200", "2.0"))) {
    $sub = Join-Path $OutputDirectory $scaleSpec[0]
    New-Item -ItemType Directory -Force -Path $sub | Out-Null
    foreach ($theme in "light", "dark") {
        $p = Start-Process $exe -ArgumentList "--demo", "`"$demo`"", "/theme=$theme", "/scale=$($scaleSpec[1])", "--snapshot", "`"$sub`"" -Wait -PassThru
        if ($p.ExitCode -ne 0) {
            $layoutFile = Join-Path $sub "windows-layout-$theme.json"
            if (Test-Path $layoutFile) { Write-Host (Get-Content $layoutFile -Raw) }
            throw "Snapshot failed ($theme @ $($scaleSpec[1])x, exit $($p.ExitCode))"
        }
    }
    & $py (Join-Path $root "tools\check_snapshots.py") --manifest $demo --platform windows --expected-scale $($scaleSpec[1]) --dir $sub
    if ($LASTEXITCODE -ne 0) { throw "Snapshot validation failed for $($scaleSpec[0])" }
}

# 4. Long-string stress fixture snapshots (Light/Dark at 100%)
$stressDir = Join-Path $OutputDirectory "stress"
New-Item -ItemType Directory -Force -Path $stressDir | Out-Null
foreach ($theme in "light", "dark") {
    $p = Start-Process $exe -ArgumentList "--demo", "`"$stress`"", "/theme=$theme", "/scale=1.0", "--snapshot", "`"$stressDir`"" -Wait -PassThru
    if ($p.ExitCode -ne 0) {
        $layoutFile = Join-Path $stressDir "windows-layout-$theme.json"
        if (Test-Path $layoutFile) { Write-Host (Get-Content $layoutFile -Raw) }
        throw "Stress snapshot failed ($theme, exit $($p.ExitCode))"
    }
}
& $py (Join-Path $root "tools\check_snapshots.py") --manifest $stress --platform windows --expected-scale 1.0 --dir $stressDir
if ($LASTEXITCODE -ne 0) { throw "Stress snapshot validation failed" }

# 5. Starlight Odyssey showcase UI-tree dump and Light/Dark snapshots (100% DPI)
$showcase = Join-Path $root "examples\starlight-odyssey"
$showcaseTree = Join-Path $OutputDirectory "ui-tree-showcase-windows.json"
$p = Start-Process $exe -ArgumentList "--demo", "`"$showcase`"", "--theme", "light", "--dump-ui-tree", "`"$showcaseTree`"" -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Showcase --dump-ui-tree failed (exit $($p.ExitCode))" }
$showcaseDir = Join-Path $OutputDirectory "showcase"
New-Item -ItemType Directory -Force -Path $showcaseDir | Out-Null
foreach ($theme in "light", "dark") {
    $p = Start-Process $exe -ArgumentList "--demo", "`"$showcase`"", "/theme=$theme", "/scale=1.0", "--snapshot", "`"$showcaseDir`"" -Wait -PassThru
    if ($p.ExitCode -ne 0) {
        $layoutFile = Join-Path $showcaseDir "windows-layout-$theme.json"
        if (Test-Path $layoutFile) { Write-Host (Get-Content $layoutFile -Raw) }
        throw "Showcase snapshot failed ($theme, exit $($p.ExitCode))"
    }
}
& $py (Join-Path $root "tools\check_snapshots.py") --manifest $showcase --platform windows --expected-scale 1.0 --dir $showcaseDir
if ($LASTEXITCODE -ne 0) { throw "Showcase snapshot validation failed" }

# 6. Japanese (--locale ja) UI-tree dump and Light/Dark snapshots (100% DPI)
$jaTree = Join-Path $OutputDirectory "ui-tree-ja-windows.json"
$p = Start-Process $exe -ArgumentList "--demo", "`"$demo`"", "--locale", "ja", "--theme", "light", "--dump-ui-tree", "`"$jaTree`"" -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Japanese --dump-ui-tree failed (exit $($p.ExitCode))" }
$jaDir = Join-Path $OutputDirectory "ja"
New-Item -ItemType Directory -Force -Path $jaDir | Out-Null
foreach ($theme in "light", "dark") {
    $p = Start-Process $exe -ArgumentList "--demo", "`"$demo`"", "--locale", "ja", "/theme=$theme", "/scale=1.0", "--snapshot", "`"$jaDir`"" -Wait -PassThru
    if ($p.ExitCode -ne 0) {
        $layoutFile = Join-Path $jaDir "windows-layout-$theme.json"
        if (Test-Path $layoutFile) { Write-Host (Get-Content $layoutFile -Raw) }
        throw "Japanese snapshot failed ($theme, exit $($p.ExitCode))"
    }
}
& $py (Join-Path $root "tools\check_snapshots.py") --manifest $demo --platform windows --expected-scale 1.0 --dir $jaDir
if ($LASTEXITCODE -ne 0) { throw "Japanese snapshot validation failed" }

# 7. Mock Brain Tumbler UI-tree dump and Light/Dark snapshots (100% DPI)
$mockBt = Join-Path $root "tests\fixtures\mock-brain-tumbler"
$mockBtTree = Join-Path $OutputDirectory "ui-tree-mock-bt-windows.json"
$p = Start-Process $exe -ArgumentList "--demo", "`"$mockBt`"", "--theme", "light", "--dump-ui-tree", "`"$mockBtTree`"" -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Mock Brain Tumbler --dump-ui-tree failed (exit $($p.ExitCode))" }
$mockBtDir = Join-Path $OutputDirectory "mock-bt"
New-Item -ItemType Directory -Force -Path $mockBtDir | Out-Null
foreach ($theme in "light", "dark") {
    $p = Start-Process $exe -ArgumentList "--demo", "`"$mockBt`"", "/theme=$theme", "/scale=1.0", "--snapshot", "`"$mockBtDir`"" -Wait -PassThru
    if ($p.ExitCode -ne 0) {
        $layoutFile = Join-Path $mockBtDir "windows-layout-$theme.json"
        if (Test-Path $layoutFile) { Write-Host (Get-Content $layoutFile -Raw) }
        throw "Mock Brain Tumbler snapshot failed ($theme, exit $($p.ExitCode))"
    }
}
& $py (Join-Path $root "tools\check_snapshots.py") --manifest $mockBt --platform windows --expected-scale 1.0 --dir $mockBtDir
if ($LASTEXITCODE -ne 0) { throw "Mock Brain Tumbler snapshot validation failed" }

# 8. Mock DCotE UI-tree dump and Light/Dark snapshots (100% DPI)
$mockDcote = Join-Path $root "tests\fixtures\mock-dcote"
$mockDcoteTree = Join-Path $OutputDirectory "ui-tree-mock-dcote-windows.json"
$p = Start-Process $exe -ArgumentList "--demo", "`"$mockDcote`"", "--theme", "light", "--dump-ui-tree", "`"$mockDcoteTree`"" -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Mock DCotE --dump-ui-tree failed (exit $($p.ExitCode))" }
$mockDcoteDir = Join-Path $OutputDirectory "mock-dcote"
New-Item -ItemType Directory -Force -Path $mockDcoteDir | Out-Null
foreach ($theme in "light", "dark") {
    $p = Start-Process $exe -ArgumentList "--demo", "`"$mockDcote`"", "/theme=$theme", "/scale=1.0", "--snapshot", "`"$mockDcoteDir`"" -Wait -PassThru
    if ($p.ExitCode -ne 0) {
        $layoutFile = Join-Path $mockDcoteDir "windows-layout-$theme.json"
        if (Test-Path $layoutFile) { Write-Host (Get-Content $layoutFile -Raw) }
        throw "Mock DCotE snapshot failed ($theme, exit $($p.ExitCode))"
    }
}
& $py (Join-Path $root "tools\check_snapshots.py") --manifest $mockDcote --platform windows --expected-scale 1.0 --dir $mockDcoteDir
if ($LASTEXITCODE -ne 0) { throw "Mock DCotE snapshot validation failed" }

# 9. Windows shell unit tests (PrepProgressDialog)
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -property installationPath
$csc = Join-Path $vs "MSBuild\Current\Bin\Roslyn\csc.exe"
if (-not (Test-Path $csc)) { throw "Roslyn csc.exe not found" }
$fw = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319"
$refs = @("System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll") | ForEach-Object { "/reference:$fw\$_" }
$shellTestExe = Join-Path $PSScriptRoot "out\PsylaunchShellTests.exe"
$shellTestSources = @(
    Get-ChildItem (Join-Path $PSScriptRoot "Core\*.cs") | ForEach-Object FullName
    Get-ChildItem (Join-Path $PSScriptRoot "Shell\*.cs") | ForEach-Object FullName
    (Join-Path $PSScriptRoot "Tests\ShellTests.cs")
)
& $csc /nologo /target:exe /optimize+ /langversion:7.3 /warnaserror+ /platform:anycpu /main:Psylaunch.ShellTests.ShellTestRunner "/out:$shellTestExe" @refs @shellTestSources
if ($LASTEXITCODE -ne 0) { throw "PsylaunchShellTests.exe compile failed (exit $LASTEXITCODE)" }
& $shellTestExe
if ($LASTEXITCODE -ne 0) { throw "PsylaunchShellTests.exe failed (exit $LASTEXITCODE)" }

Write-Host "ALL WINDOWS SHELL CHECKS PASSED"
