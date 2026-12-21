param(
    [switch]$Test,
    [switch]$Stage,
    [switch]$ProcessProxy,
    [switch]$Portable,
    [string]$PackageDirectory,
    [string]$ZigPath,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'The x64 .NET Framework compiler is required.' }
if ($Test -and $Stage) { throw 'Choose either -Test or -Stage.' }

Push-Location $PSScriptRoot
try {
    if (!$OutputDirectory) {
        $OutputDirectory = if ($Test) { 'dist\tests' } elseif ($Stage) { 'dist\stage' } elseif ($Portable) { 'dist\portable' } else { 'dist' }
    }
    $output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
    $options = @(
        '/nologo', '/codepage:65001', '/optimize+', '/platform:x64',
        "/lib:$(Split-Path -Parent $compiler)\WPF", '/r:WindowsBase.dll', '/r:PresentationCore.dll',
        '/r:PresentationFramework.dll', '/r:System.Xaml.dll',
        '/resource:src\dashboard.xaml,dashboard.xaml', '/resource:src\styles.xaml,styles.xaml',
        '/r:System.Web.Extensions.dll', '/r:System.ServiceModel.dll', '/r:System.Drawing.dll',
        '/win32icon:assets\amber.ico', '/resource:assets\proxy-hub.ico,light.ico',
        '/win32manifest:src\proxy-hub.manifest'
    )
    $sources = Get-ChildItem -LiteralPath 'src' -File -Filter '*.cs' | Select-Object -ExpandProperty FullName
    if ($Portable) { $options += '/define:PROXYHUB_PORTABLE' }
    if ($ProcessProxy) {
        $native = @{ OutputDirectory = $output }
        if ($ZigPath) { $native.ZigPath = $ZigPath }
        if ($PackageDirectory) { $native.PackageDirectory = $PackageDirectory }
        & "$PSScriptRoot\build-relay.ps1" @native
        $options += "/resource:$output\relay\relay.sha256,relay.sha256"
    }
    if ($Test) {
        $exe = Join-Path $output 'tests.exe'
        $options += '/target:exe', '/main:ProxyHub.Tests', '/define:PROXYHUB_TESTS'
        $sources += Get-ChildItem -LiteralPath 'tests' -File -Filter '*.cs' | Select-Object -ExpandProperty FullName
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
