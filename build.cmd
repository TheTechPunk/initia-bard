@echo off
rem Builds InitiaBard.exe with the C# compiler that ships with Windows (.NET Framework 4.8). No installs needed.
rem BARD_BUILD is the build number auto-update compares (GitHub Actions sets it; a local build is 0, so the
rem next release replaces it).
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
cd /d "%~dp0"
if "%BARD_BUILD%"=="" set BARD_BUILD=0
if "%LORE_LABEL%"=="" set LORE_LABEL=dev
> BuildInfo.cs echo [assembly: System.Reflection.AssemblyVersion("2.1.%BARD_BUILD%.0")] public static class BuildInfo { public const int Build = %BARD_BUILD%; public const string Label = "%LORE_LABEL%"; }
rem Lore's face (Face.cs, FaceHost.cs) needs the WebView2 SDK: fetched once into wv2\ (wv2.ps1), embedded below.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0wv2.ps1"
if errorlevel 1 exit /b 1
"%CSC%" /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 /out:InitiaBard.exe /win32icon:icon\initia-bard-green.ico ^
  /resource:icon\initia-bard-green.ico,initia-bard-green.ico /resource:icon\initia-bard-amber.ico,initia-bard-amber.ico ^
  /resource:icon\initia-bard-red.ico,initia-bard-red.ico /resource:icon\initia-bard-grey.ico,initia-bard-grey.ico ^
  /resource:icon\lore-ready.ico,lore-ready.ico /resource:icon\lore-rec.ico,lore-rec.ico /resource:icon\lore-listening.ico,lore-listening.ico /resource:icon\lore-error.ico,lore-error.ico /resource:icon\lore-off.ico,lore-off.ico ^
  /resource:wv2\Microsoft.Web.WebView2.Core.dll,wv2.Microsoft.Web.WebView2.Core.dll /resource:wv2\Microsoft.Web.WebView2.WinForms.dll,wv2.Microsoft.Web.WebView2.WinForms.dll /resource:wv2\WebView2Loader.dll,wv2.WebView2Loader.dll ^
  /r:wv2\Microsoft.Web.WebView2.Core.dll /r:wv2\Microsoft.Web.WebView2.WinForms.dll ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll /r:System.Net.Http.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
  App.cs Initia.cs PocketBard.cs PbBridge.cs Setup.cs Updater.cs Reports.cs CodexMod.cs Ears.cs Audio.cs LocalApi.cs Deck.cs Mic.cs Face.cs FaceHost.cs Install.cs Config.cs Brand.cs ConfigTransfer.cs Diag.cs FaceGlyph.cs Splash.cs Supervisor.cs Supervise.cs Welcome.cs Push.cs Table.cs BuildInfo.cs
if errorlevel 1 exit /b 1
echo Built %~dp0InitiaBard.exe (build %BARD_BUILD%)
