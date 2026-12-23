# Installs the elevated background agent into an admin-only folder and registers it as the
# "GameHelper-Console" scheduled task. Run from an ADMINISTRATOR PowerShell after every build:
#   pwsh -File tools\register-task.ps1
# The task runs with highest privileges, so its exe and DLLs must not be writable by normal users:
# they are copied to %ProgramFiles%\GameHelper (inherits Program Files' admin-only ACL) instead of
# running straight from the source tree's bin folder.
param(
    [string]$Configuration = "Release",
    [string]$InstallDir = (Join-Path $env:ProgramFiles "GameHelper")
)

$ErrorActionPreference = "Stop"
$identity = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this from an elevated (administrator) PowerShell."
}

$root  = Split-Path $PSScriptRoot -Parent
$build = Join-Path $root "src\GameHelper.Console\bin\$Configuration\net48"
if (-not (Test-Path (Join-Path $build "GameHelper.Console.exe"))) { throw "Build first ($Configuration): $build not found. Run .\build.ps1" }

# Stop the running agent so its files can be replaced.
Stop-ScheduledTask -TaskName "GameHelper-Console" -ErrorAction SilentlyContinue
Get-Process GameHelper.Console -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir\*" -or $_.Path -like "$build\*" } |
    ForEach-Object { $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(8000)) { $_.Kill() } }

# Mirror the build output (robocopy exit codes below 8 mean success).
robocopy $build $InstallDir /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }
$global:LASTEXITCODE = 0

# Reset the folder to Program Files' inherited ACL (admins/SYSTEM full, users read+execute).
icacls $InstallDir /reset /T /Q | Out-Null
if ($LASTEXITCODE -ne 0) { throw "icacls failed ($LASTEXITCODE)" }

$exe = Join-Path $InstallDir "GameHelper.Console.exe"

# Remove the old (renamed) task if present, then register the new one.
Unregister-ScheduledTask -TaskName "WarzoneHelper-Console" -Confirm:$false -ErrorAction SilentlyContinue

$action    = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $InstallDir
# The interactive user (also correct when this script itself runs as SYSTEM, e.g. via an agent).
$user = (Get-CimInstance Win32_ComputerSystem).UserName
if (-not $user) { $user = "$env:USERDOMAIN\$env:USERNAME" }
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
# No 72 h default time limit and no battery restrictions: the agent runs for the whole session.
$settings  = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName "GameHelper-Console" -Action $action -Principal $principal -Settings $settings -Force | Out-Null

Start-ScheduledTask -TaskName "GameHelper-Console"
Write-Host "Installed to $InstallDir and started GameHelper-Console -> $exe" -ForegroundColor Green
