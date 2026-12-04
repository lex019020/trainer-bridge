<#
.SYNOPSIS
  Build Trainer Bridge here and work with it on the Windows PC next to the trainer over SSH.
  The SSH host (alias from ~/.ssh/config) comes from -HostAlias, else $env:TRAINER_BRIDGE_HOST,
  else the first line of scripts\laptop.host (not in git), else "trainer-laptop".

.EXAMPLE
  .\scripts\laptop.ps1 -Deploy [-Start]       # build, copy to the laptop, (re)start the bridge in the user's session
  .\scripts\laptop.ps1 -Run 'trainer-test info'   # run a command of TrainerBridge.exe in the SSH session, output here
  .\scripts\laptop.ps1 -Start | -Stop | -Status
  .\scripts\laptop.ps1 -Logs [-Tail 200] [-Follow] [-Cli]
  .\scripts\laptop.ps1 -Summary -Since 17:00:00 [-Tail 40]   # connection events in the bridge log (after a long ride)
  .\scripts\laptop.ps1 -Screenshot            # PNG of the laptop screen into .\screenshots
  .\scripts\laptop.ps1 -Shortcut              # desktop shortcut "Trainer Bridge" on the laptop
  .\scripts\laptop.ps1 -Exec 'Get-Process'    # any PowerShell on the laptop
#>
[CmdletBinding()]
param(
    [switch]$Deploy,
    [switch]$Start,
    [switch]$Stop,
    [switch]$Status,
    [string]$Run,
    [switch]$Logs,
    [int]$Tail = 120,
    [switch]$Follow,
    [switch]$Cli,
    [switch]$Screenshot,
    [switch]$Summary,
    [string]$Since = '00:00:00',
    [switch]$Shortcut,
    [string]$Exec,
    [string]$HostAlias
)
$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
if (-not $HostAlias) {
    $hostFile = Join-Path $PSScriptRoot 'laptop.host'
    $HostAlias = if ($env:TRAINER_BRIDGE_HOST) { $env:TRAINER_BRIDGE_HOST }
                 elseif (Test-Path $hostFile) { (Get-Content $hostFile -TotalCount 1).Trim() }
                 else { 'trainer-laptop' }
}

# Helpers defined on the laptop side of every remote script.
$RemoteLib = @'
$AppDir = Join-Path $env:LOCALAPPDATA 'TrainerBridge\app'
$Exe = Join-Path $AppDir 'TrainerBridge.exe'
$DataDir = Join-Path $env:APPDATA 'TrainerBridge'
function Invoke-InUserSession([string]$File, [string]$Arguments, [string]$Purpose, [int]$WaitSeconds = 0) {
    # GUI only works in the interactive session: a one-off scheduled task with LogonType Interactive.
    $name = "TrainerBridge-$Purpose"
    $action = if ($Arguments) { New-ScheduledTaskAction -Execute $File -Argument $Arguments -WorkingDirectory (Split-Path $File) }
              else { New-ScheduledTaskAction -Execute $File -WorkingDirectory (Split-Path $File) }
    $principal = New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)
    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings -Force | Out-Null
    Start-ScheduledTask -TaskName $name
    if ($WaitSeconds -gt 0) {
        $deadline = (Get-Date).AddSeconds($WaitSeconds)
        do { Start-Sleep -Milliseconds 400 } while ((Get-ScheduledTask -TaskName $name).State -eq 'Running' -and (Get-Date) -lt $deadline)
    } else { Start-Sleep -Seconds 1 }
    $info = Get-ScheduledTaskInfo -TaskName $name
    Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
    if ($info.LastTaskResult -eq 0x41303 -or $info.LastTaskResult -eq 0x8004130F) { 'The user is not signed in to Windows on the laptop.' }
}
function Get-Bridge { Get-CimInstance Win32_Process -Filter "Name='TrainerBridge.exe'" }
function Stop-Bridge {
    $p = @(Get-Bridge | Where-Object { $_.CommandLine -notmatch 'trainer-test|click-test|meter-test' })
    if (-not $p) { return }
    if (Test-Path $Exe) { & $Exe shutdown | ForEach-Object { "  $_" } }
    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Bridge) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    if (Get-Bridge) { 'The bridge did not exit, stopping it forcibly'; Get-Bridge | ForEach-Object { Stop-Process -Id $_.ProcessId -Force } }
    else { 'Bridge stopped' }
}
function Start-Bridge {
    if (Get-Bridge) { 'The bridge is already running'; return }
    Invoke-InUserSession $Exe '' 'Start'
    Start-Sleep -Seconds 2
    if (Get-Bridge) { 'Bridge started' } else { 'The bridge did not start: see the log' }
}
'@

function Invoke-Remote([string]$Script) {
    $wrapped = "`$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; `$ErrorActionPreference='Stop'; " +
        "& { try {`n" + $RemoteLib + "`n" + $Script + "`n} catch { 'ERROR: ' + (`$_ | Out-String).Trim(); exit 1 } } *>&1 | ForEach-Object { `"`$_`" }"
    if ($env:TB_DEBUG) { Write-Host $Script }
    $b64 = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($wrapped))
    $ErrorActionPreference = 'Continue'
    if ($b64.Length -lt 7000) {
        # -EncodedCommand: no quoting issues. Longer ones got cut off on the way through sshd, and piping the
        # script through stdin hangs when this script itself runs without a console, so those go as a file.
        & ssh -o ConnectTimeout=8 -o BatchMode=yes $HostAlias "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $b64" | Out-Host
    } else {
        $tmp = Join-Path ([IO.Path]::GetTempPath()) ("tb-remote-{0}.ps1" -f [guid]::NewGuid().ToString('N'))
        [IO.File]::WriteAllText($tmp, $wrapped, (New-Object Text.UTF8Encoding($true)))
        & scp -q -o BatchMode=yes $tmp "${HostAlias}:trainer-bridge-deploy/remote.ps1" | Out-Host
        Remove-Item $tmp -ErrorAction SilentlyContinue
        & ssh -o ConnectTimeout=8 -o BatchMode=yes $HostAlias 'powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$HOME\trainer-bridge-deploy\remote.ps1"' | Out-Host
    }
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($code -eq 255) { throw "No SSH connection to $HostAlias" }
    return $code
}

function Invoke-Scp([string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    & scp -q -o BatchMode=yes @Arguments
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($code -ne 0) { throw "scp exited with code $code" }
}

if ($Deploy) {
    $out = Join-Path $Root 'artifacts\publish'
    $zip = Join-Path $Root 'artifacts\TrainerBridge.zip'
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    Write-Host '== Building' -ForegroundColor Cyan
    & dotnet publish (Join-Path $Root 'src\TrainerBridge\TrainerBridge.csproj') -c Release -o $out --nologo -v quiet -p:DebugType=embedded
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
    Write-Host '== Copying to the laptop' -ForegroundColor Cyan
    $null = Invoke-Remote 'New-Item -ItemType Directory -Force -Path (Join-Path $HOME "trainer-bridge-deploy") | Out-Null'
    Invoke-Scp @($zip, "${HostAlias}:trainer-bridge-deploy/")
    $startLine = if ($Start) { 'Start-Bridge' } else { '' }
    $code = Invoke-Remote @"
if (Get-Bridge | Where-Object { `$_.CommandLine -match 'trainer-test|click-test|meter-test|dircon-probe' }) { throw 'A test command is running on the laptop; wait for it to finish' }
Stop-Bridge
New-Item -ItemType Directory -Force -Path `$AppDir | Out-Null
# what a build brings goes; an unlock helper put next to the bridge (and its own files) stays, as with an update
Get-ChildItem `$AppDir | Where-Object { `$_.Name -like 'TrainerBridge*' -or `$_.Extension -eq '.dll' } | Remove-Item -Recurse -Force
Expand-Archive -Path (Join-Path `$HOME 'trainer-bridge-deploy\TrainerBridge.zip') -DestinationPath `$AppDir -Force
& `$Exe --version | ForEach-Object { "Installed: `$_" }
$startLine
"@
    exit $code
}

if ($Run) {
    # Output of a WinExe is captured through the pipe; PowerShell waits for it because of the pipeline.
    $escaped = $Run.Replace("'", "''")
    exit (Invoke-Remote "`$argsList = '$escaped' -split ' +'; & `$Exe @argsList | ForEach-Object { `"`$_`" }; exit `$LASTEXITCODE")
}

if ($Start) { exit (Invoke-Remote 'Start-Bridge') }
if ($Stop) { exit (Invoke-Remote 'Stop-Bridge') }

if ($Status) {
    exit (Invoke-Remote @'
"Bridge:   " + $(if (Test-Path $Exe) { (& $Exe --version | Out-String).Trim() } else { 'not installed' })
$p = Get-Bridge
"Process:  " + $(if ($p) { ($p | ForEach-Object { "pid $($_.ProcessId) $($_.CommandLine)" }) -join '; ' } else { 'none' })
"Others:   " + ((Get-Process | Where-Object { $_.ProcessName -match 'MyWhoosh|bike_control' } | ForEach-Object { $_.ProcessName }) -join ', ')
if ($p -and (Test-Path $Exe)) { & $Exe status | ForEach-Object { "$_" } }
'@)
}

if ($Logs) {
    $prefix = if ($Cli) { 'cli' } else { 'bridge' }
    $wait = if ($Follow) { ' -Wait' } else { '' }
    exit (Invoke-Remote "`$f = Get-ChildItem (Join-Path `$DataDir 'logs') -Filter '$prefix-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1; if (-not `$f) { 'No logs' } else { Get-Content `$f.FullName -Tail $Tail -Encoding UTF8$wait }")
}

if ($Summary) {
    # Connection events in today's bridge log since -Since (HH:mm:ss): a quick check after a long ride.
    exit (Invoke-Remote @"
`$f = Get-ChildItem (Join-Path `$DataDir 'logs') -Filter 'bridge-*.log' | Sort-Object LastWriteTime | Select-Object -Last 1
`$lines = @(Get-Content `$f.FullName -Encoding UTF8 | Where-Object { `$_ -ge '$Since' })
"Log lines since ${Since}: " + `$lines.Count + ' (' + `$(if (`$lines) { `$lines[0].Substring(0, 8) + ' .. ' + `$lines[-1].Substring(0, 8) } else { '-' }) + ')'
foreach (`$p in 'starting', 'link lost', 'link restored', 'back after keep-alive RESET', 'no connection within', 'trainer: connection', 'trainer disconnected', 'MyWhoosh connections', 'mode ', 'WRN', 'ERR') {
    '{0,-30} {1}' -f `$p, @(`$lines | Where-Object { `$_.Contains(`$p) }).Count
}
'--- notable lines:'
`$lines | Where-Object { `$_ -match 'WRN|ERR|link lost|no connection within|trainer: connection|trainer disconnected|MyWhoosh connections|starting|stopping' } | Select-Object -Last $Tail
if (Get-Bridge) { '--- status:'; & `$Exe status | ForEach-Object { "`$_" } }
"@)
}

if ($Screenshot) {
    $shot = @'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
[W.U]::SetProcessDPIAware() | Out-Null
$r = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bmp = New-Object System.Drawing.Bitmap $r.Width, $r.Height
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size)
$bmp.Save((Join-Path $env:TEMP 'trainer-bridge-shot.png'), [System.Drawing.Imaging.ImageFormat]::Png)
'@
    $b64 = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($shot))
    $null = Invoke-Remote @"
Remove-Item (Join-Path `$env:TEMP 'trainer-bridge-shot.png') -ErrorAction SilentlyContinue
Invoke-InUserSession 'C:\Windows\System32\conhost.exe' '--headless powershell.exe -NoProfile -WindowStyle Hidden -EncodedCommand $b64' 'Shot' -WaitSeconds 20
if (-not (Test-Path (Join-Path `$env:TEMP 'trainer-bridge-shot.png'))) { throw 'No screenshot was made' }
"@
    $dir = Join-Path $Root 'screenshots'
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $file = Join-Path $dir ("laptop-{0:yyyyMMdd-HHmmss}.png" -f (Get-Date))
    Invoke-Scp @("${HostAlias}:AppData/Local/Temp/trainer-bridge-shot.png", $file)
    $null = Invoke-Remote "Remove-Item (Join-Path `$env:TEMP 'trainer-bridge-shot.png') -ErrorAction SilentlyContinue"
    Write-Output $file
    exit 0
}

if ($Shortcut) {
    exit (Invoke-Remote @'
$desktop = [Environment]::GetFolderPath('Desktop')
$ws = New-Object -ComObject WScript.Shell
$lnk = $ws.CreateShortcut((Join-Path $desktop 'Trainer Bridge.lnk'))
$lnk.TargetPath = $Exe
$lnk.WorkingDirectory = $AppDir
$lnk.Description = 'ERG and virtual gears for MyWhoosh (start before MyWhoosh)'
$lnk.IconLocation = "$Exe,0"
$lnk.Save()
"Shortcut: " + (Join-Path $desktop 'Trainer Bridge.lnk')
'@)
}

if ($Exec) { exit (Invoke-Remote $Exec) }

Get-Help $MyInvocation.MyCommand.Path -Examples
