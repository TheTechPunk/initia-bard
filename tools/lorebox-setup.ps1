# Sets up the cloud test computer ("lore-box", Google Cloud, Windows Server 2022) for Lore and Claude's hands.
# The Director pastes one line into PowerShell on the box (over Remote Desktop):
#   irm https://raw.githubusercontent.com/TheTechPunk/initia-bard/main/tools/lorebox-setup.ps1 | iex
# It asks for admin once, then:
#   - turns off Server Manager at sign-in, the screen saver, sleep and the idle lock (Claude needs a live screen)
#   - starts Windows Audio (Pocket Bard and Spotify need a sound device)
#   - installs Lore Desktop (quietly) and ticks "Let Claude drive this computer" (hands.json)
#   - installs Steam (quietly), then opens the Spotify and Pocket Bard installers for you to click through
#   - adds a task that keeps the screen alive when Remote Desktop is closed (tools/lorebox-keepalive.ps1)
#   - puts Sysinternals Autologon and a "Disconnect (keep screen alive)" shortcut on the desktop
# Safe to run again. Nothing here holds a password or key: you type those into the apps yourself.
$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  $self = Join-Path $env:TEMP 'lorebox-setup.ps1'
  if ($PSCommandPath) { Copy-Item $PSCommandPath $self -Force } else {
    Invoke-WebRequest 'https://raw.githubusercontent.com/TheTechPunk/initia-bard/main/tools/lorebox-setup.ps1' -OutFile $self -UseBasicParsing
  }
  Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$self`""
  return
}

function Step($t) { Write-Host ''; Write-Host "== $t" -ForegroundColor Cyan }
function Get($url, $file) {
  $out = Join-Path $env:TEMP $file
  for ($i = 1; $i -le 3; $i++) {
    try { Invoke-WebRequest $url -OutFile $out -UseBasicParsing; return $out } catch { Write-Host "  download try $i failed: $($_.Exception.Message)"; Start-Sleep 3 }
  }
  throw "Couldn't download $url"
}
# Starts a program as the signed-in user without admin rights (Spotify refuses to install as admin).
function StartAsUser($exe) { Start-Process explorer.exe -ArgumentList "`"$exe`"" }
$desk = [Environment]::GetFolderPath('Desktop')
$lad = [Environment]::GetFolderPath('LocalApplicationData')

Step 'Quiet Windows Server: no Server Manager, no sleep, no screen lock'
try { Get-ScheduledTask -TaskName ServerManager -ErrorAction Stop | Disable-ScheduledTask | Out-Null } catch {}
New-ItemProperty 'HKCU:\Software\Microsoft\ServerManager' -Name DoNotOpenServerManagerAtLogon -Value 1 -PropertyType DWord -Force -ErrorAction SilentlyContinue | Out-Null
powercfg /change monitor-timeout-ac 0; powercfg /change standby-timeout-ac 0
New-Item 'HKCU:\Control Panel\Desktop' -Force -ErrorAction SilentlyContinue | Out-Null
Set-ItemProperty 'HKCU:\Control Panel\Desktop' -Name ScreenSaveActive -Value '0'
Set-ItemProperty 'HKCU:\Control Panel\Desktop' -Name ScreenSaverIsSecure -Value '0'
New-Item 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Personalization' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Personalization' -Name NoLockScreen -Value 1 -Type DWord
Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -Name InactivityTimeoutSecs -Value 0 -Type DWord

Step 'Sound: Windows Audio on'
Set-Service Audiosrv -StartupType Automatic; Set-Service AudioEndpointBuilder -StartupType Automatic
Start-Service AudioEndpointBuilder -ErrorAction SilentlyContinue; Start-Service Audiosrv -ErrorAction SilentlyContinue
Get-Service Audiosrv | Format-Table -AutoSize Name, Status | Out-String | Write-Host

Step "Lore Desktop (with Claude's hands on)"
$ib = Join-Path $lad 'InitiaBard'
New-Item $ib -ItemType Directory -Force | Out-Null
Set-Content (Join-Path $ib 'hands.json') '{"on":true}' -Encoding ASCII
$lore = Get 'https://github.com/TheTechPunk/initia-bard/releases/download/lore-desktop-latest/Lore.exe' 'Lore.exe'
Start-Process $lore -ArgumentList '--install --quiet' -Wait
$installed = Join-Path $lad 'Programs\Lore Desktop\Lore.exe'
if (Test-Path $installed) { StartAsUser $installed; Write-Host '  Installed and started. Its setup window will ask you to pair: approve the 6-digit code in Initia.' }
else { Write-Host '  Lore Desktop did not install; starting the downloaded copy instead.'; StartAsUser $lore }

Step 'Steam (quiet install)'
$steamExe = "${env:ProgramFiles(x86)}\Steam\steam.exe"
if (-not (Test-Path $steamExe)) { $s = Get 'https://cdn.cloudflare.steamstatic.com/client/installer/SteamSetup.exe' 'SteamSetup.exe'; Start-Process $s -ArgumentList '/S' -Wait }
if (Test-Path $steamExe) { Write-Host '  Installed. Sign in when it opens.'; StartAsUser $steamExe } else { Write-Host '  Steam did not install; get it from store.steampowered.com.' }

Step 'Spotify (click through its installer)'
if (-not (Test-Path (Join-Path $env:APPDATA 'Spotify\Spotify.exe'))) { StartAsUser (Get 'https://download.scdn.co/SpotifySetup.exe' 'SpotifySetup.exe') } else { Write-Host '  Already installed.' }

Step 'Pocket Bard (click through its installer)'
try { StartAsUser (Get 'https://downloads.pocketbard.app/desktop/releases/v3.2.4-b245/pocketbard.exe' 'pocketbard.exe') }
catch { Write-Host '  Download failed; opening the download page.'; Start-Process 'https://pocketbard.app/download' }

Step 'Autologon (so the box signs itself in after Lore starts it)'
try {
  $zip = Get 'https://download.sysinternals.com/files/AutoLogon.zip' 'AutoLogon.zip'
  $dir = Join-Path $desk 'Autologon'; Expand-Archive $zip $dir -Force
  Write-Host "  On your desktop: Autologon\Autologon64.exe. Run it, type your Windows password, press Enable."
} catch { Write-Host "  Couldn't get Autologon: $($_.Exception.Message)" }

Step 'Keep the screen alive when Remote Desktop closes'
try { Invoke-Expression (Invoke-WebRequest 'https://raw.githubusercontent.com/TheTechPunk/initia-bard/main/tools/lorebox-keepalive.ps1' -UseBasicParsing).Content } catch { Write-Host "  keep-alive task failed: $($_.Exception.Message)" }

Step 'Desktop shortcut: Disconnect (keep screen alive)'
$cmd = @'
@echo off
rem Ends Remote Desktop but hands this session to the console, so the screen stays live for Lore and Claude.
net session >nul 2>&1 || (powershell -NoProfile -Command "Start-Process '%~f0' -Verb RunAs" & exit /b)
for /f "tokens=3" %%s in ('query session %USERNAME% ^| findstr /i "rdp-tcp"') do %windir%\System32\tscon.exe %%s /dest:console
'@
Set-Content (Join-Path $desk 'Disconnect (keep screen alive).cmd') $cmd -Encoding ASCII

Step 'Done'
Write-Host 'Left for you: approve Lore''s pairing code in Initia, sign in to Steam, Spotify and Pocket Bard,'
Write-Host 'run Autologon, then leave with "Disconnect (keep screen alive)" on the desktop. Claude takes it from there.' -ForegroundColor Green
Read-Host 'Press Enter to close'
