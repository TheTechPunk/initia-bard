@echo off
rem Builds InitiaBard.exe (or Lore.exe: set BARD_NAME=Lore) with the C# compiler that ships with Windows (.NET Framework 4.8). No installs needed.
rem BARD_BUILD is the build number auto-update compares (GitHub Actions sets it; a local build is 0, so the
rem next release replaces it).
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
cd /d "%~dp0"
if "%BARD_BUILD%"=="" set BARD_BUILD=0
rem BARD_NAME picks the program (Brand.cs): InitiaBard (the old name, the bridge for installed copies) or Lore.
if "%BARD_NAME%"=="" set BARD_NAME=InitiaBard
> BuildInfo.cs echo public static class BuildInfo { public const int Build = %BARD_BUILD%; }
"%CSC%" /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 /out:%BARD_NAME%.exe /win32icon:icon\initia-bard-green.ico ^
  /resource:icon\initia-bard-green.ico,initia-bard-green.ico /resource:icon\initia-bard-amber.ico,initia-bard-amber.ico ^
  /resource:icon\initia-bard-red.ico,initia-bard-red.ico /resource:icon\initia-bard-grey.ico,initia-bard-grey.ico ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll /r:System.Net.Http.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
  App.cs Initia.cs PocketBard.cs PbBridge.cs Setup.cs Updater.cs Reports.cs CodexMod.cs Ears.cs Audio.cs LocalApi.cs Deck.cs Brand.cs Migration.cs AppMigration.cs BuildInfo.cs
if errorlevel 1 exit /b 1
echo Built %~dp0%BARD_NAME%.exe (build %BARD_BUILD%)
