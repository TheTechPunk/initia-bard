# Keeps the cloud test computer's screen alive when Remote Desktop is closed, so Lore and Claude's hands keep working.
# Closing Remote Desktop (the X) leaves the session "disconnected": no screen, so screenshots fail with
# "The handle is invalid" and Pocket Bard can't be clicked. This adds a Windows task that runs as SYSTEM whenever a
# Remote Desktop session disconnects and moves it back to the console (tscon), unlocked.
# Run once (asks for admin):
#   irm https://raw.githubusercontent.com/TheTechPunk/initia-bard/main/tools/lorebox-keepalive.ps1 | iex
# Safe to run again. Undo: Unregister-ScheduledTask 'Lore box - keep screen alive' -Confirm:$false
$ErrorActionPreference = 'Stop'
$url = 'https://raw.githubusercontent.com/TheTechPunk/initia-bard/main/tools/lorebox-keepalive.ps1'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  $self = Join-Path $env:TEMP 'lorebox-keepalive.ps1'
  if ($PSCommandPath) { Copy-Item $PSCommandPath $self -Force } else { Invoke-WebRequest $url -OutFile $self -UseBasicParsing }
  Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$self`""
  return
}

$dir = Join-Path $env:ProgramData 'LoreBox'
New-Item $dir -ItemType Directory -Force | Out-Null
$worker = Join-Path $dir 'to-console.ps1'
# Runs as SYSTEM: every disconnected user session goes back to the console (only one can hold it; the first wins).
Set-Content $worker -Encoding ASCII -Value @'
Start-Sleep -Seconds 2
$lines = (& "$env:windir\System32\query.exe" session 2>$null) | Select-Object -Skip 1
foreach ($l in $lines) {
  $t = $l.Substring(1).Trim() -split '\s+'
  # Disconnected user sessions show as: <user> <id> Disc  (no session name)
  if ($t.Count -ge 3 -and $t[2] -eq 'Disc' -and $t[1] -match '^\d+$' -and $t[1] -ne '0' -and $t[0] -ne 'services') {
    & "$env:windir\System32\tscon.exe" $t[1] /dest:console
    "$(Get-Date -Format s) moved session $($t[1]) ($($t[0])) to the console: exit $LASTEXITCODE" | Add-Content (Join-Path $env:ProgramData 'LoreBox\keepalive.log')
    break
  }
}
'@

$name = 'Lore box - keep screen alive'
$xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Moves a disconnected Remote Desktop session back to the console so Lore and Claude's hands keep a live screen (initia-bard tools/lorebox-keepalive.ps1).</Description></RegistrationInfo>
  <Triggers>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Subscription>&lt;QueryList&gt;&lt;Query Id="0" Path="Microsoft-Windows-TerminalServices-LocalSessionManager/Operational"&gt;&lt;Select Path="Microsoft-Windows-TerminalServices-LocalSessionManager/Operational"&gt;*[System[(EventID=24)]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription>
    </EventTrigger>
  </Triggers>
  <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT2M</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context="Author">
    <Exec><Command>powershell.exe</Command><Arguments>-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "$worker"</Arguments></Exec>
  </Actions>
</Task>
"@
Register-ScheduledTask -TaskName $name -Xml $xml -Force | Out-Null
Write-Host "Added '$name'. Closing Remote Desktop now keeps the screen alive." -ForegroundColor Green
# If a session is already disconnected (someone closed Remote Desktop earlier), fix it now.
Start-ScheduledTask -TaskName $name
