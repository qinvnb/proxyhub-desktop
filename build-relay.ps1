# Optional x64 native component. Never runs upstream installers, scripts, or the driver.
param(
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$ZigPath,
    [string]$PackageDirectory = (Join-Path $PSScriptRoot 'dist\packages')
)
$ErrorActionPreference = 'Stop'
if ($ZigPath) {
    $ZigPath = (Resolve-Path -LiteralPath $ZigPath).Path
} else {
    $vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    }
    if (!$vs) { throw 'Install Visual Studio Build Tools with C++ x64 and a Windows SDK, or specify -ZigPath.' }
}
$null = New-Item -ItemType Directory -Path $PackageDirectory -Force
$PackageDirectory = (Resolve-Path -LiteralPath $PackageDirectory).Path
$out = (New-Item -ItemType Directory -Path (Join-Path $OutputDirectory 'relay') -Force).FullName
$work = (New-Item -ItemType Directory -Path (Join-Path $PackageDirectory ([guid]::NewGuid().ToString('N')))).FullName
$revision = '3e611b87a0aee2fcee79966b5c498d7b7c83fcc0'
function Expand-RelayDependency($name, $url, $expected) {
    $archive = Join-Path $PackageDirectory $name
    if (!(Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest -Uri $url -OutFile $archive -UseBasicParsing -TimeoutSec 90
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $expected) {
        throw "Package checksum mismatch: $name"
    }
    Expand-Archive -LiteralPath $archive -DestinationPath $work -Force
}
try {
    Expand-RelayDependency 'ProxyBridge-4.4.0.zip' "https://codeload.github.com/InterceptSuite/ProxyBridge/zip/$revision" '3F6C28FF1D54F5E8120C7FC9426886812B34ECB0A6E631901C22E9FAA0F5F7D6'
    Expand-RelayDependency 'WinDivert-2.2.2-A.zip' 'https://github.com/basil00/WinDivert/releases/download/v2.2.2/WinDivert-2.2.2-A.zip' '63CB41763BB4B20F600B6DE04E991A9C2BE73279E317D4D82F237B150C5F3F15'
    $wd = Join-Path $work 'WinDivert-2.2.2-A'
    $pb = Join-Path $work "ProxyBridge-$revision"
    $src = Join-Path $pb 'Windows\src'
    $file = Join-Path $src 'ProxyBridge.c'
    $code = [IO.File]::ReadAllText($file)
    # Keep Windows firewall policy and DNS cache under the user's control.
    $begin = $code.IndexOf('// Windows Firewall rule for the relay.')
    $end = $code.IndexOf('PROXYBRIDGE_API BOOL ProxyBridge_Start(void)')
    $thread = 'g_fw_thread = CreateThread(NULL, 0, fw_ensure_thread, NULL, 0, NULL);'
    if ($begin -lt 0 -or $end -le $begin -or !$code.Contains($thread)) { throw 'Unexpected relay startup source.' }
    $code = $code.Remove($begin,$end-$begin).Insert($begin,"static HANDLE g_fw_thread = NULL;`n")
    $code = $code.Replace($thread,'').Replace('flush_dns_resolver_cache();','(void)0;')
    if ($code.Contains('netsh.exe') -or $code.Contains('fw_ensure_thread')) { throw 'Unexpected firewall code.' }
    [IO.File]::WriteAllText($file,$code,[Text.UTF8Encoding]::new($false))
    $rules = Join-Path $src 'pb_rules.c'
    [IO.File]::WriteAllText($rules,[IO.File]::ReadAllText($rules).Replace('flush_dns_resolver_cache();','(void)0;'),[Text.UTF8Encoding]::new($false))

    # Use the local compiler environment without executing build scripts from the archives.
    if ($ZigPath) {
        # The MinGW headers define __forceinline with external linkage.
        $header = Join-Path $src 'pb_internal.h'
        [IO.File]::WriteAllText($header,[IO.File]::ReadAllText($header).Replace('static __forceinline','static inline'),[Text.UTF8Encoding]::new($false))
    } else {
        $dev = Join-Path $vs 'Common7\Tools\Launch-VsDevShell.ps1'
        & $dev -Arch amd64 -HostArch amd64 -SkipAutomaticLocation | Out-Null
    }
    Push-Location $src
    try {
        $units = @('ProxyBridge.c','pb_util.c','pb_process.c','pb_rules.c','pb_proxy.c','pb_dns.c','pb_socks5.c','pb_http.c','pb_conntrack.c','pb_relay.c','pb_udp.c','pb_sockmap.c')
        if ($ZigPath) {
            & $ZigPath cc -target x86_64-windows-gnu -shared -O2 -fms-extensions -DPROXYBRIDGE_EXPORTS -D_CRT_SECURE_NO_WARNINGS -D_WINSOCK_DEPRECATED_NO_WARNINGS -DNDEBUG "-I$wd\include" @units "$wd\x64\WinDivert.lib" -lws2_32 -liphlpapi -ladvapi32 -o ProxyHubCore.dll
        } else {
            & cl.exe /nologo /LD /O2 /MT /utf-8 /guard:cf /DPROXYBRIDGE_EXPORTS /D_CRT_SECURE_NO_WARNINGS /D_WINSOCK_DEPRECATED_NO_WARNINGS /DNDEBUG "/I$wd\include" @units /link /DYNAMICBASE /NXCOMPAT /guard:cf "/LIBPATH:$wd\x64" WinDivert.lib ws2_32.lib iphlpapi.lib advapi32.lib "/OUT:ProxyHubCore.dll"
        }
        if ($LASTEXITCODE -ne 0) { throw 'Native relay compilation failed.' }
        Copy-Item -LiteralPath 'ProxyHubCore.dll',"$wd\x64\WinDivert.dll","$wd\x64\WinDivert64.sys" -Destination $out -Force
        Copy-Item -LiteralPath "$pb\LICENSE" -Destination "$out\LICENSE-ProxyBridge.txt" -Force
        Copy-Item -LiteralPath "$wd\LICENSE" -Destination "$out\LICENSE-WinDivert.txt" -Force
        Copy-Item -LiteralPath "$PSScriptRoot\docs\relay-notices.md" -Destination $out -Force
        $hashes = foreach($f in 'ProxyHubCore.dll','WinDivert.dll','WinDivert64.sys') {
            (Get-FileHash -LiteralPath (Join-Path $out $f) -Algorithm SHA256).Hash
        }
        [IO.File]::WriteAllLines("$out\relay.sha256",[string[]]$hashes,[Text.Encoding]::ASCII)
    } finally { Pop-Location }
} finally {
    # Only the unique extraction directory created above belongs to this build.
    $path = [IO.Path]::GetFullPath($work)
    if ([IO.Path]::GetDirectoryName($path) -eq $PackageDirectory -and [IO.Path]::GetFileName($path) -match '^[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $path -Force -Recurse
    }
}
