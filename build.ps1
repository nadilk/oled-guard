param([string]$Iscc, [switch]$RebuildIcon)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $compiler = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    # Keep standalone clones from writing into a shared parent directory.
    $projectRoot = $PSScriptRoot
    if ((Split-Path -Leaf $PSScriptRoot) -eq 'source') {
        $projectRoot = Split-Path -Parent $PSScriptRoot
    }
    $releaseDir = Join-Path $projectRoot 'releases'
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
    if ($RebuildIcon) {
        New-Item -ItemType Directory -Path 'build' -Force | Out-Null
        & $compiler /nologo /out:build\Icon.exe tools\Icon.cs
        if ($LASTEXITCODE) { throw 'Icon renderer did not compile' }
        & .\build\Icon.exe
        if ($LASTEXITCODE) { throw 'Icon rendering failed' }
    }
    $common = '/nologo','/unsafe','/optimize+','/platform:x64','/codepage:65001',
              '/r:System.Web.Extensions.dll','/win32icon:assets\OLED-Guard.ico','/resource:assets\OLED-Guard.ico,OLED-Guard.ico'
    $sources = 'Guard.cs','Ui.cs','DisplayGuard.cs','DimmedPointer.cs','OverlayProbe.cs','Updates.cs','Motion.cs','DesktopCapture.cs','Preferences.cs','OledTaskbar.cs',
               'Startup.cs','InternalDisplay.cs','Version.cs','UpdateMenu.cs'
    foreach ($edition in 'INSTALLED','PORTABLE') {
        $testExe = Join-Path $env:TEMP ("OLED-Tests-" + [Guid]::NewGuid().ToString('N') + ".exe")
        try {
            Write-Output "Testing $edition"
            & $compiler @common "/define:$edition" /main:Tests "/out:$testExe" @sources Tests.cs
            if ($LASTEXITCODE) { throw 'Tests did not compile' }
            & $testExe
            if ($LASTEXITCODE) { throw 'Tests failed' }
        } finally {
            if (Test-Path -LiteralPath $testExe) { Remove-Item -LiteralPath $testExe }
        }
    }
    & $compiler @common /define:PORTABLE /target:winexe "/out:$releaseDir\OLED-Guard-Portable.exe" @sources
    if ($LASTEXITCODE) { throw 'Portable build failed' }
    if ($Iscc) {
        New-Item -ItemType Directory -Path 'build\installed' -Force | Out-Null
        & $compiler @common /define:INSTALLED /target:winexe /out:build\installed\OLED-Guard.exe @sources
        if ($LASTEXITCODE) { throw 'Installed build failed' }
        & $Iscc /Q "/DReleaseDir=$releaseDir" installer\OLED-Guard.iss
        if ($LASTEXITCODE) { throw 'Installer build failed' }
    }
} finally { Pop-Location }
