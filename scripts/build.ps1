param(
    [ValidateSet('App', 'Tests', 'All')]
    [string] $Target = 'All',
    [switch] $PrepareRelease
)
$ErrorActionPreference = 'Stop'
if ($PrepareRelease -and $Target -ne 'All') {
    throw 'Preparing a release requires building the application and running the tests.'
}
$root = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'Windows .NET Framework 4.x C# compiler was not found.'
}
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Path $bin -Force | Out-Null
$refs = @(
    'System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Xml.Linq.dll', 'System.Xaml.dll',
    'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll', 'System.Windows.Forms.dll'
) | ForEach-Object { "/reference:$(Join-Path $framework $_)" }
$refs += @(
    'WindowsBase.dll', 'PresentationCore.dll', 'PresentationFramework.dll',
    'UIAutomationClient.dll', 'UIAutomationTypes.dll'
) | ForEach-Object { "/reference:$(Join-Path $framework "WPF\$_")" }
$sources = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -Filter '*.cs' | ForEach-Object FullName)
$common = @('/nologo', '/langversion:5', '/codepage:65001', '/platform:anycpu', '/optimize+', '/warnaserror+') + $refs
if ($Target -in 'App', 'All') {
    & $compiler @common /target:winexe "/win32manifest:$root\src\app.manifest" /main:HisNursing.App "/out:$bin\HIS Nursing Extractor.exe" @sources
    if ($LASTEXITCODE -ne 0) { throw 'Application compile failed.' }
}
if ($Target -in 'Tests', 'All') {
    & $compiler @common /target:exe /main:HisNursing.Tests "/out:$bin\HIS Nursing Extractor.Tests.exe" @sources "$root\tests\Tests.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Test compile failed.' }
    & "$bin\HIS Nursing Extractor.Tests.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}
if ($Target -in 'App', 'All') {
    if (Get-Command git -ErrorAction SilentlyContinue) {
        $commit = & git -C $root rev-parse HEAD
        if ($LASTEXITCODE -eq 0 -and $commit -match '^[0-9a-f]{40} = Join-Path $root 'release'
    New-Item -ItemType Directory -Path $release -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $bin 'HIS Nursing Extractor.exe') -Destination $release -Force
}
) {
            $commit | Set-Content -LiteralPath (Join-Path $bin 'built-commit.txt') -Encoding ASCII
        }
    }
}
if ($PrepareRelease) {
    $release = Join-Path $root 'release'
    New-Item -ItemType Directory -Path $release -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $bin 'HIS Nursing Extractor.exe') -Destination $release -Force
}
