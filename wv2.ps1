# Fetches the WebView2 SDK (Microsoft.Web.WebView2 on NuGet) into wv2\ for build.cmd: the two .NET DLLs Lore's face
# compiles against and WebView2Loader.dll. build.cmd embeds all three in InitiaBard.exe (FaceHost.cs WebView2Setup).
# Keep the version in step with WebView2Setup.SdkVersion.
$ErrorActionPreference = 'Stop'
$v = '1.0.2903.40'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$out = Join-Path $here 'wv2'
if ((Test-Path (Join-Path $out 'Microsoft.Web.WebView2.Core.dll')) -and (Test-Path (Join-Path $out 'version.txt')) -and ((Get-Content (Join-Path $out 'version.txt')) -eq $v)) { exit 0 }
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$zip = Join-Path $env:TEMP "webview2-$v.zip"
$pkg = Join-Path $env:TEMP "webview2-$v"
Invoke-WebRequest -UseBasicParsing "https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/$v" -OutFile $zip
if (Test-Path $pkg) { Remove-Item -Recurse -Force $pkg }
Expand-Archive $zip $pkg
New-Item -ItemType Directory -Force $out | Out-Null
$lib = @('net462', 'net45') | ForEach-Object { Join-Path $pkg "lib\$_" } | Where-Object { Test-Path (Join-Path $_ 'Microsoft.Web.WebView2.Core.dll') } | Select-Object -First 1
if (-not $lib) { throw 'WebView2 package layout changed: no lib\net462 or lib\net45' }
Copy-Item (Join-Path $lib 'Microsoft.Web.WebView2.Core.dll') $out -Force
Copy-Item (Join-Path $lib 'Microsoft.Web.WebView2.WinForms.dll') $out -Force
Copy-Item (Join-Path $pkg 'runtimes\win-x64\native\WebView2Loader.dll') $out -Force
Set-Content (Join-Path $out 'version.txt') $v
Write-Host "WebView2 SDK $v in $out (from $lib)"
