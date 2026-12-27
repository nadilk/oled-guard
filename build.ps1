param([string]$Iscc, [switch]$RebuildIcon)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $compiler = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    foreach ($folder in 'build','dist') {
        if (!(Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder | Out-Null }
    }
    if ($RebuildIcon) {
        & $compiler /nologo /out:build\Icon.exe tools\Icon.cs
        if ($LASTEXITCODE) { throw 'Icon renderer did not compile' }
        & .\build\Icon.exe
        if ($LASTEXITCODE) { throw 'Icon rendering failed' }
    }
    $common = '/nologo','/unsafe','/optimize+','/platform:x64','/codepage:65001',
              '/r:System.Web.Extensions.dll','/r:System.Management.dll','/win32icon:assets\OLED-Guard.ico','/resource:assets\OLED-Guard.ico,OLED-Guard.ico'
    $sources = 'Guard.cs','DisplayGuard.cs','OverlayProbe.cs','Updates.cs','Motion.cs','DesktopCapture.cs','Preferences.cs','OledTaskbar.cs',
               'Startup.cs','InternalDisplay.cs','Version.cs','UpdateMenu.cs','Brightness.cs'
    $testExe = Join-Path $env:TEMP ("OLED-Tests-" + [Guid]::NewGuid().ToString('N') + ".exe")
    try {
        & $compiler @common /main:Tests "/out:$testExe" @sources Tests.cs
        if ($LASTEXITCODE) { throw 'Tests did not compile' }
        & $testExe
        if ($LASTEXITCODE) { throw 'Tests failed' }
    } finally {
        if (Test-Path -LiteralPath $testExe) { Remove-Item -LiteralPath $testExe }
    }
    & $compiler @common /target:winexe /out:dist\OLED-Guard.exe @sources
    if ($LASTEXITCODE) { throw 'Build failed' }
    if ($Iscc) {
        & $Iscc /Q installer\OLED-Guard.iss
        if ($LASTEXITCODE) { throw 'Installer build failed' }
    }
} finally { Pop-Location }
