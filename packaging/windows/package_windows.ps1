param(
    [Parameter(Mandatory = $true)][string]$ManifestDir,
    [Parameter(Mandatory = $false)][string]$PsylaunchDir = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [Parameter(Mandatory = $false)][string]$OutDir = (Join-Path (Get-Location) "dist-windows"),
    [Parameter(Mandatory = $false)][string]$Arch = "x64",
    [Parameter(Mandatory = $false)][string]$ExeName = "",
    [Parameter(Mandatory = $false)][bool]$BuildSetup = $true,
    [Parameter(Mandatory = $false)][string]$SetupExeName = ""
)

$ErrorActionPreference = "Stop"

$manifestPath = Join-Path $ManifestDir "launcher.json"
if (-not (Test-Path $manifestPath)) { throw "Missing $manifestPath" }
$manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
$productId = $manifest.product.id
$version = $manifest.product.version
$nameKey = $manifest.product.nameKey
$stringsPath = Join-Path $ManifestDir "uiStrings\strings.json"
if (-not (Test-Path $stringsPath)) { $stringsPath = Join-Path $ManifestDir "strings.json" }
$appName = $productId
if (Test-Path $stringsPath) {
    $strings = Get-Content $stringsPath -Raw | ConvertFrom-Json
    if ($strings.strings -and $strings.strings.$nameKey) {
        $appName = $strings.strings.$nameKey
    } elseif ($strings.$nameKey) {
        $appName = $strings.$nameKey
    }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$stageDir = Join-Path $OutDir "$productId-$version-windows-$Arch"
if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

# Build branded Windows executable with Roslyn csc.exe (.NET Framework 4, C# 7.3)
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -property installationPath
$csc = Join-Path $vs "MSBuild\Current\Bin\Roslyn\csc.exe"
if (-not (Test-Path $csc)) { throw "Roslyn csc.exe not found" }

$fw = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319"
if ([string]::IsNullOrWhiteSpace($ExeName)) {
    $exeFile = "$productId.exe"
} else {
    if ($ExeName -notmatch '^[A-Za-z0-9._-]+\.exe$' -or $ExeName.StartsWith('.') -or $ExeName.Contains('..')) {
        throw "Invalid -ExeName '$ExeName': must be a plain .exe filename with only letters, digits, '.', '_', or '-'."
    }
    $exeFile = $ExeName
}
$exeOut = Join-Path $stageDir $exeFile
$winDir = Join-Path $PsylaunchDir "platforms\windows"
$manifestXml = Join-Path $winDir "app.manifest"
$sources = @(Get-ChildItem -Path (Join-Path $winDir "Core"), (Join-Path $winDir "Shell") -Filter *.cs | ForEach-Object { $_.FullName })
$numericVer = "$($version.Split('-')[0]).0"

$asmInfo = Join-Path $stageDir "_AssemblyInfo.cs"
@"
using System.Reflection;
[assembly: AssemblyTitle("$($appName.Replace('"', '\"'))")]
[assembly: AssemblyProduct("$($appName.Replace('"', '\"'))")]
[assembly: AssemblyVersion("$numericVer")]
[assembly: AssemblyFileVersion("$numericVer")]
[assembly: AssemblyInformationalVersion("$($version.Replace('"', '\"'))")]
"@ | Set-Content -Path $asmInfo -Encoding UTF8

$cscArgs = @(
    "/nologo", "/target:winexe", "/langversion:7.3", "/warnaserror+", "/optimize+", "/platform:anycpu",
    "/win32manifest:$manifestXml",
    "/out:$exeOut",
    "/reference:$fw\System.dll", "/reference:$fw\System.Core.dll", "/reference:$fw\System.Drawing.dll", "/reference:$fw\System.Windows.Forms.dll"
)
$icoPath = Join-Path $ManifestDir "icon.ico"
if (Test-Path $icoPath) { $cscArgs += "/win32icon:$icoPath" }
$cscArgs += $asmInfo
$cscArgs += $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "csc.exe failed ($LASTEXITCODE)" }
Remove-Item $asmInfo -Force

# Copy manifest, std_controls, theme_tokens, LICENSE, and THIRD_PARTY_NOTICES
Copy-Item -Path (Join-Path $ManifestDir "*") -Destination $stageDir -Recurse -Force
Copy-Item -Path (Join-Path $PsylaunchDir "core\std_controls.json") -Destination (Join-Path $stageDir "std_controls.json") -Force
Copy-Item -Path (Join-Path $PsylaunchDir "core\theme_tokens.json") -Destination (Join-Path $stageDir "theme_tokens.json") -Force
Copy-Item -Path (Join-Path $PsylaunchDir "LICENSE") -Destination (Join-Path $stageDir "LICENSE") -Force
Copy-Item -Path (Join-Path $PsylaunchDir "THIRD_PARTY_NOTICES.md") -Destination (Join-Path $stageDir "THIRD_PARTY_NOTICES.md") -Force

# URI scheme and Discord join registration helpers (use runtime %~dp0, never build-machine paths)
$uriScheme = $manifest.product.uriScheme
$discordId = $manifest.product.discordAppId
if (-not $discordId -and $manifest.capabilities -and $manifest.capabilities.multiplayer) {
    $discordId = $manifest.capabilities.multiplayer.discordAppId
}
$schemes = @()
if ($uriScheme) { $schemes += [string]$uriScheme }
if ($discordId) { $schemes += "discord-$discordId" }
if ($schemes.Count -gt 0) {
    $unregLines = @("Windows Registry Editor Version 5.00", "")
    $cmdLines = @("@echo off", "set `"EXE=%~dp0$exeFile`"")
    foreach ($sch in $schemes) {
        $unregLines += "[-HKEY_CURRENT_USER\Software\Classes\$sch]"
        $cmdLines += "reg add `"HKCU\Software\Classes\$sch`" /ve /d `"URL:$appName Protocol`" /f"
        $cmdLines += "reg add `"HKCU\Software\Classes\$sch`" /v `"URL Protocol`" /d `"`" /f"
        $cmdLines += "reg add `"HKCU\Software\Classes\$sch\shell\open\command`" /ve /d `"\`"%EXE%\`" \`"%1\`"`" /f"
    }
    ($unregLines -join "`r`n") | Set-Content -Path (Join-Path $stageDir "unregister_uri_scheme.reg") -Encoding UTF8
    ($cmdLines -join "`r`n") | Set-Content -Path (Join-Path $stageDir "register_uri_scheme.cmd") -Encoding ASCII
}

# Optional Authenticode signing placeholder:
# if ($env:WINDOWS_SIGN_THUMBPRINT) { signtool sign /sha1 $env:WINDOWS_SIGN_THUMBPRINT /tr http://timestamp.digicert.com /td sha256 /fd sha256 $exeOut }

Write-Host "Packaged Windows bundle at $stageDir"

if ($BuildSetup) {
    if ([string]::IsNullOrWhiteSpace($SetupExeName)) {
        $setupFile = "$productId-$version-windows-$Arch-setup.exe"
    } else {
        if ($SetupExeName -notmatch '^[A-Za-z0-9._-]+\.exe$' -or $SetupExeName.StartsWith('.') -or $SetupExeName.Contains('..')) {
            throw "Invalid -SetupExeName '$SetupExeName': must be a plain .exe filename with only letters, digits, '.', '_', or '-'."
        }
        $setupFile = $SetupExeName
    }

    $setupTempDir = Join-Path $OutDir "_setup_tmp_$productId"
    if (Test-Path $setupTempDir) { Remove-Item -Recurse -Force $setupTempDir }
    New-Item -ItemType Directory -Force -Path $setupTempDir | Out-Null

    try {
        # Merge ui.setup.* from core/std_controls.json with optional consumer overrides.
        $uiMap = @{}
        $stdJsonPath = Join-Path $PsylaunchDir "core\std_controls.json"
        if (Test-Path $stdJsonPath) {
            $stdDoc = Get-Content $stdJsonPath -Raw | ConvertFrom-Json
            if ($stdDoc.uiStrings) {
                foreach ($prop in $stdDoc.uiStrings.PSObject.Properties) {
                    if ($prop.Name.StartsWith("ui.setup.")) {
                        $uiMap[$prop.Name] = [string]$prop.Value
                    }
                }
            }
        }
        $consumerStrings = $null
        if (Test-Path $stringsPath) {
            $consumerStrings = Get-Content $stringsPath -Raw | ConvertFrom-Json
            if ($consumerStrings.uiStrings) {
                foreach ($prop in $consumerStrings.uiStrings.PSObject.Properties) {
                    if ($prop.Name.StartsWith("ui.setup.")) {
                        $uiMap[$prop.Name] = [string]$prop.Value
                    }
                }
            }
            if ($consumerStrings.strings) {
                foreach ($prop in $consumerStrings.strings.PSObject.Properties) {
                    if ($prop.Name.StartsWith("ui.setup.")) {
                        $uiMap[$prop.Name] = [string]$prop.Value
                    }
                }
            }
        }

        $eyebrow = ""
        $eyebrowKey = $manifest.product.eyebrowKey
        if ($eyebrowKey -and $consumerStrings) {
            if ($consumerStrings.strings -and $consumerStrings.strings.$eyebrowKey) {
                $eyebrow = [string]$consumerStrings.strings.$eyebrowKey
            } elseif ($consumerStrings.$eyebrowKey) {
                $eyebrow = [string]$consumerStrings.$eyebrowKey
            }
        }

        $publisher = if ($manifest.product.publisher) { [string]$manifest.product.publisher } else { $appName }
        $repoUrl = ""
        if ($manifest.product.repository) {
            $repoUrl = "https://github.com/$($manifest.product.repository)"
        }
        $accentColor = ""
        $heroStart = "#1b2838"
        $heroEnd = "#0f172a"
        if ($manifest.product.theme) {
            if ($manifest.product.theme.accent) { $accentColor = [string]$manifest.product.theme.accent }
            if ($manifest.product.theme.heroStart) { $heroStart = [string]$manifest.product.theme.heroStart }
            if ($manifest.product.theme.heroEnd) { $heroEnd = [string]$manifest.product.theme.heroEnd }
        }

        $setupConfig = [ordered]@{
            productId            = [string]$productId
            appName              = [string]$appName
            eyebrow              = [string]$eyebrow
            version              = [string]$version
            publisher            = [string]$publisher
            repositoryUrl        = [string]$repoUrl
            exeName              = [string]$exeFile
            setupFileName        = [string]$setupFile
            defaultInstallSubdir = [string]$productId
            accentColor          = [string]$accentColor
            heroStart            = [string]$heroStart
            heroEnd              = [string]$heroEnd
            uriSchemes           = @($schemes)
            processNames         = @([System.IO.Path]::GetFileNameWithoutExtension($exeFile))
            uiStrings            = $uiMap
        }
        $setupConfigPath = Join-Path $setupTempDir "setup-config.json"
        $setupConfig | ConvertTo-Json -Depth 6 | Set-Content -Path $setupConfigPath -Encoding UTF8

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $payloadZip = Join-Path $setupTempDir "payload.zip"
        [System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $payloadZip)

        $setupAsmInfo = Join-Path $setupTempDir "_SetupAssemblyInfo.cs"
        @"
using System.Reflection;
[assembly: AssemblyTitle("$($appName.Replace('"', '\"')) Setup")]
[assembly: AssemblyProduct("$($appName.Replace('"', '\"'))")]
[assembly: AssemblyVersion("$numericVer")]
[assembly: AssemblyFileVersion("$numericVer")]
[assembly: AssemblyInformationalVersion("$($version.Replace('"', '\"'))")]
"@ | Set-Content -Path $setupAsmInfo -Encoding UTF8

        $setupDir = Join-Path $PsylaunchDir "packaging\windows\setup"
        $setupSources = @(
            $setupAsmInfo
            (Join-Path $winDir "Core\MiniJson.cs")
            (Join-Path $winDir "Shell\Theme.cs")
            (Join-Path $winDir "Shell\FolderPicker.cs")
        ) + @(Get-ChildItem -Path $setupDir -Filter *.cs | ForEach-Object { $_.FullName })

        $setupOut = Join-Path $OutDir $setupFile
        $setupCscArgs = @(
            "/nologo", "/target:winexe", "/langversion:7.3", "/warnaserror+", "/optimize+", "/platform:anycpu",
            "/define:PSYLAUNCH_SETUP",
            "/win32manifest:$manifestXml",
            "/resource:$payloadZip,payload.zip",
            "/resource:$setupConfigPath,setup-config.json",
            "/out:$setupOut",
            "/reference:$fw\System.dll", "/reference:$fw\System.Core.dll", "/reference:$fw\System.Drawing.dll", "/reference:$fw\System.Windows.Forms.dll"
        )
        if (Test-Path $icoPath) { $setupCscArgs += "/win32icon:$icoPath" }
        $setupCscArgs += $setupSources

        & $csc @setupCscArgs
        if ($LASTEXITCODE -ne 0) { throw "Setup csc.exe failed ($LASTEXITCODE)" }

        $hash = (Get-FileHash -Path $setupOut -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $setupFile" | Set-Content -Path "$setupOut.sha256" -Encoding ASCII
        Write-Host "Packaged Windows setup executable at $setupOut"
    }
    finally {
        if (Test-Path $setupTempDir) { Remove-Item -Recurse -Force $setupTempDir }
    }
}

