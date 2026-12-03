@echo off
rem Migration tests on Windows (CI runs this after build.cmd): real junctions, a test registry key, a held-open file, DPAPI.
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
cd /d "%~dp0"
"%CSC%" /nologo /out:MigrationTests.exe /r:System.Web.Extensions.dll /r:System.Security.dll ..\Migration.cs MigrationTests.cs || exit /b 1
set ARGS=
if exist ..\Lore.exe set ARGS=..\Lore.exe
if exist ..\InitiaBard.exe set ARGS=%ARGS% ..\InitiaBard.exe
MigrationTests.exe %ARGS%
set RC=%ERRORLEVEL%
reg delete HKCU\Software\LoreMigrationTest /f >nul 2>&1
exit /b %RC%
