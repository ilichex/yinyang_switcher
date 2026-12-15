param([switch]$Desktop, [switch]$Browser)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$out = 'build/windows'
New-Item $out -ItemType Directory -Force | Out-Null
New-Item build/interop -ItemType Directory -Force | Out-Null
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path "$fx\csc.exe")) { $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$csc = Join-Path $fx 'csc.exe'
if (!(Test-Path $csc)) { throw 'Windows with .NET Framework 4.8 is required.' }

# Use the same frequency lists as the macOS version. Fail if the format changes.
$lexicon = Get-Content -Raw -Encoding UTF8 'Sources/SwitcherCore/Lexicon.swift'
$words = foreach ($group in 'ru','en','code') {
    $section = [regex]::Match($lexicon, '(?s)static let ' + $group + ':.*?words\("""(.*?)"""\)')
    if (!$section.Success) { throw "Missing dictionary: $group" }
    $section.Groups[1].Value.Trim() -replace '\s+', ' '
}
[System.IO.File]::WriteAllLines((Join-Path $PWD "$out/words.txt"), [string[]]$words, [Text.Encoding]::UTF8)

# Embed the OS UI Automation type library. No COM wrapper DLL to distribute.
$tlbimp = Join-Path ${env:ProgramFiles(x86)} 'Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\x64\TlbImp.exe'
if (!(Test-Path $tlbimp)) { $tlbimp = Join-Path ${env:ProgramFiles(x86)} 'Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\TlbImp.exe' }
if (!(Test-Path $tlbimp)) { throw 'Install Windows SDK .NET Framework 4.8 Tools to build from source.' }
& $tlbimp "$env:WINDIR\System32\UIAutomationCore.dll" "/out:build/interop/NativeUIA.dll" /namespace:NativeUIA /silent
if ($LASTEXITCODE) { throw 'UI Automation type library import failed' }
$common = @('/nologo', '/optimize+', '/warnaserror+', '/codepage:65001', '/platform:anycpu',
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll', '/r:System.Security.dll',
    "/link:build/interop/NativeUIA.dll",
    "/resource:$out/words.txt,Words")
$source = @(Get-ChildItem 'windows/src/*.cs' | ForEach-Object { $_.FullName })
$test = @(Get-ChildItem 'windows/test/*.cs' | ForEach-Object { $_.FullName })
& $csc @common /target:winexe /win32manifest:windows/app.manifest /win32icon:windows/YinYang.ico "/out:$out/YinYang.exe" @source
if ($LASTEXITCODE) { throw "Build failed: $LASTEXITCODE" }
if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -match '^windows-v([0-9]+\.[0-9]+\.[0-9]+)$') {
    $expectedVersion = $Matches[1] + '.0'
    $actualVersion = (Get-Item "$out/YinYang.exe").VersionInfo.FileVersion
    if ($actualVersion -ne $expectedVersion) { throw "EXE version $actualVersion does not match release $expectedVersion" }
}
& $csc @common /target:exe /define:YY_TEST /main:YinYang.Checks "/out:$out/Checks.exe" @source @test
if ($LASTEXITCODE) { throw "Test compilation failed: $LASTEXITCODE" }

& "$out/Checks.exe"
if ($LASTEXITCODE) { throw "Converter checks failed: $LASTEXITCODE" }
if ($Desktop) {
    & "$out/Checks.exe" desktop
    if ($LASTEXITCODE) { throw "Desktop checks failed: $LASTEXITCODE" }
}
if ($Browser) {
    $chrome = Join-Path $env:ProgramFiles "Google\Chrome\Application\chrome.exe"
    if (!(Test-Path $chrome)) { throw "No Chrome installed" }
    & "$out/Checks.exe" browser $chrome
    if ($LASTEXITCODE) { throw "Browser checks failed: $LASTEXITCODE" }
}
$hash = (Get-FileHash "$out/YinYang.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  YinYang.exe" | Set-Content -Encoding ascii "$out/YinYang.exe.sha256"
Write-Output "YinYang.exe SHA-256: $hash"
