param(
    [Parameter(Mandatory = $true)][string]$ManifestDir,
    [Parameter(Mandatory = $false)][string]$PsylaunchDir = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [Parameter(Mandatory = $false)][string]$OutDir = (Join-Path (Get-Location) "dist-windows"),
    [Parameter(Mandatory = $false)][string]$Arch = "x64"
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
$exeName = "$productId-$version-windows-$Arch.exe"
$exeOut = Join-Path $stageDir $exeName
$winDir = Join-Path $PsylaunchDir "platforms\windows"
$manifestXml = Join-Path $winDir "app.manifest"
$sources = @(Get-ChildItem -Path (Join-Path $winDir "Core"), (Join-Path $winDir "Shell") -Filter *.cs | ForEach-Object { $_.FullName })

$asmInfo = Join-Path $stageDir "_AssemblyInfo.cs"
@"
using System.Reflection;
[assembly: AssemblyTitle("$($appName.Replace('"', '\"'))")]
[assembly: AssemblyProduct("$($appName.Replace('"', '\"'))")]
[assembly: AssemblyVersion("$($version.Split('-')[0]).0")]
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

# Copy manifest, std_controls, LICENSE, and THIRD_PARTY_NOTICES
Copy-Item -Path (Join-Path $ManifestDir "*") -Destination $stageDir -Recurse -Force
Copy-Item -Path (Join-Path $PsylaunchDir "core\std_controls.json") -Destination (Join-Path $stageDir "std_controls.json") -Force
Copy-Item -Path (Join-Path $PsylaunchDir "LICENSE") -Destination (Join-Path $stageDir "LICENSE") -Force
Copy-Item -Path (Join-Path $PsylaunchDir "THIRD_PARTY_NOTICES.md") -Destination (Join-Path $stageDir "THIRD_PARTY_NOTICES.md") -Force

# URI scheme and Discord join registration helpers
$uriScheme = $manifest.product.uriScheme
$discordId = $manifest.product.discordAppId
if (-not $discordId -and $manifest.capabilities -and $manifest.capabilities.multiplayer) {
    $discordId = $manifest.capabilities.multiplayer.discordAppId
}
$schemes = @()
if ($uriScheme) { $schemes += [string]$uriScheme }
if ($discordId) { $schemes += "discord-$discordId" }
if ($schemes.Count -gt 0) {
    $escapedExe = $exeOut.Replace("\", "\\")
    $regLines = @("Windows Registry Editor Version 5.00", "")
    $unregLines = @("Windows Registry Editor Version 5.00", "")
    $cmdLines = @("@echo off", "set `"EXE=%~dp0$exeName`"")
    foreach ($sch in $schemes) {
        $regLines += "[HKEY_CURRENT_USER\Software\Classes\$sch]"
        $regLines += "@=`"URL:$appName Protocol`""
        $regLines += "`"URL Protocol`"=`"`""
        $regLines += ""
        $regLines += "[HKEY_CURRENT_USER\Software\Classes\$sch\shell\open\command]"
        $regLines += "@=`"\`"$escapedExe\`" \`"%1\`"`""
        $regLines += ""
        $unregLines += "[-HKEY_CURRENT_USER\Software\Classes\$sch]"
        $cmdLines += "reg add `"HKCU\Software\Classes\$sch`" /ve /d `"URL:$appName Protocol`" /f"
        $cmdLines += "reg add `"HKCU\Software\Classes\$sch`" /v `"URL Protocol`" /d `"`" /f"
        $cmdLines += "reg add `"HKCU\Software\Classes\$sch\shell\open\command`" /ve /d `"\`"%EXE%\`" \`"%1\`"`" /f"
    }
    ($regLines -join "`r`n") | Set-Content -Path (Join-Path $stageDir "register_uri_scheme.reg") -Encoding UTF8
    ($unregLines -join "`r`n") | Set-Content -Path (Join-Path $stageDir "unregister_uri_scheme.reg") -Encoding UTF8
    ($cmdLines -join "`r`n") | Set-Content -Path (Join-Path $stageDir "register_uri_scheme.cmd") -Encoding ASCII
}

# Optional Authenticode signing placeholder:
# if ($env:WINDOWS_SIGN_THUMBPRINT) { signtool sign /sha1 $env:WINDOWS_SIGN_THUMBPRINT /tr http://timestamp.digicert.com /td sha256 /fd sha256 $exeOut }

Write-Host "Packaged Windows bundle at $stageDir"
