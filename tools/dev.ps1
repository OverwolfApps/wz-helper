# Dev cycle: rebuild, then install + restart the helper. One command so it can be allowlisted
# (instead of ad-hoc compound scripts that permission rules can't match).
#   pwsh wz-helper/tools/dev.ps1            # build + install + restart (needs an elevated shell)
#   pwsh wz-helper/tools/dev.ps1 -NoRestart # just build
# The task runs the installed copy in %ProgramFiles%\WarzoneHelper, so a fresh build only takes
# effect after register-task.ps1 has copied it there.
param([switch]$NoRestart, [string]$Configuration = "Release")

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent

& dotnet build "$root\src\GameHelper.slnx" -c $Configuration
if ($LASTEXITCODE -ne 0) { Write-Host "BUILD FAILED"; exit 1 }

if (-not $NoRestart) {
  & (Join-Path $PSScriptRoot "register-task.ps1") -Configuration $Configuration
}
