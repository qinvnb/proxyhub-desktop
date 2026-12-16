param(
    [switch]$Test,
    [switch]$Stage,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'The x64 .NET Framework compiler is required.' }
if ($Test -and $Stage) { throw 'Choose either -Test or -Stage.' }

Push-Location $PSScriptRoot
try {
    if (!$OutputDirectory) {
        $OutputDirectory = if ($Test) { 'dist\tests' } elseif ($Stage) { 'dist\stage' } else { 'dist' }
    }
    $output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
    $options = @(
        '/nologo', '/codepage:65001', '/optimize+', '/platform:x64',
        '/r:System.Web.Extensions.dll', '/r:System.ServiceModel.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
        '/win32icon:assets\amber.ico', '/resource:assets\proxy-hub.ico,light.ico',
        '/win32manifest:src\proxy-hub.manifest'
    )
    $sources = Get-ChildItem -LiteralPath 'src' -File -Filter '*.cs' | Select-Object -ExpandProperty FullName
    if ($Test) {
        $exe = Join-Path $output 'tests.exe'
        $options += '/target:exe', '/main:ProxyHub.Tests'
        $sources += 'tests\tests.cs'
    } else {
        $exe = Join-Path $output 'proxy-hub-desktop.exe'
        $options += '/target:winexe'
    }
    & $compiler @options "/out:$exe" @sources
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
    Write-Host "Built $exe"
    if ($Test) {
        & $exe
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    }
} finally {
    Pop-Location
}
