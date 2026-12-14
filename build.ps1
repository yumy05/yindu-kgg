param([switch]$Test, [switch]$Screenshot)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $csc = Join-Path $fw 'csc.exe'
    if (!(Test-Path -LiteralPath $csc)) { throw 'Install .NET Framework 4.8 x64.' }
    $null = New-Item -ItemType Directory -Path bin -Force
    $settings = @('/nologo', '/optimize+', '/platform:x64', '/codepage:65001', "/lib:$fw\WPF",
        '/r:PresentationCore.dll,PresentationFramework.dll,WindowsBase.dll,System.Xaml.dll',
        '/resource:src\ui.xaml,ui.xaml', '/resource:assets\sleeve.png,sleeve.png',
        '/resource:licenses\Lucide.txt,LucideLicense.txt', '/resource:LICENSE,LICENSE',
        '/win32icon:assets\yindu.ico', '/win32manifest:src\app.manifest')
    $sources = @('src\App.cs', 'src\Shell.cs', 'src\Convert.cs', 'src\Reader.cs')
    & $csc @settings /target:winexe /out:bin\Yindu.exe @sources
    if ($LASTEXITCODE) { throw 'Build failed.' }
    if ($Test -or $Screenshot) {
        & $csc @settings /target:exe /out:bin\Tests.exe /main:Tests @sources tests\Tests.cs
        if ($LASTEXITCODE) { throw 'Test build failed.' }
        if ($Screenshot) {
            & .\bin\Tests.exe --screenshot
            if ($LASTEXITCODE) { throw 'Preview failed.' }
        }
        if ($Test) {
            & .\bin\Tests.exe
            if ($LASTEXITCODE) { throw 'Tests failed.' }
        }
    }
} finally {
    Pop-Location
}
