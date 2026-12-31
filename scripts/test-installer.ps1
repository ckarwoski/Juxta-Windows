<#
.SYNOPSIS
Installs Juxta, checks it, and uninstalls it again. Stops at the first thing that's wrong, or if Juxta is already installed.
.PARAMETER AllUsers
Installs for all users, which needs administrator rights.
#>
param([Parameter(Mandatory)] [string]$Setup, [switch]$AllUsers)
$ErrorActionPreference = 'Stop'

if ($AllUsers) {
    $target = "$env:ProgramFiles\Juxta"
    $software = 'HKLM:\Software'
    $menu = [Environment]::GetFolderPath('CommonPrograms')
    $hive = [Microsoft.Win32.Registry]::LocalMachine
    $environment = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
}
else {
    $target = "$env:LOCALAPPDATA\Programs\Juxta"
    $software = 'HKCU:\Software'
    $menu = [Environment]::GetFolderPath('Programs')
    $hive = [Microsoft.Win32.Registry]::CurrentUser
    $environment = 'Environment'
}
$quiet = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'

function Get-RawPath {
    $key = $hive.OpenSubKey($environment)
    [string]$key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
    $key.Close()
}
function Assert-That([string]$What, [bool]$Is) {
    if (-not $Is) { throw "Wrong: $What" }
    Write-Host "OK: $What"
}
function Invoke-Program([string]$Program, [string[]]$Options) {
    $process = Start-Process $Program $Options -PassThru
    $null = $process.Handle # or the exit code is lost
    if (-not $process.WaitForExit(120000)) { $process.Kill(); throw "$Program didn't finish." }
    $process.ExitCode
}

foreach ($path in $target, "$software\Classes\.juxta", "$software\Classes\Juxta.Comparison", "$menu\Juxta.lnk") {
    if (Test-Path $path) { throw "Juxta is already installed: $path" }
}
$before = Get-RawPath
$install = $quiet + $(if ($AllUsers) { '/ALLUSERS' } else { '/CURRENTUSER' })

Assert-That 'installs' ((Invoke-Program $Setup $install) -eq 0)
Assert-That 'is in the Start menu' (Test-Path "$menu\Juxta.lnk")
Assert-That 'opens .juxta files' ((Get-Item "$software\Classes\.juxta").GetValue('') -eq 'Juxta.Comparison')
Assert-That 'is on PATH' ((Get-RawPath) -ceq "$before;$target\bin")

# Its own settings folder, so it doesn't pass over to a Juxta that's already running.
$env:JUXTA_PROFILE = Join-Path ([IO.Path]::GetTempPath()) "juxta-test-$([guid]::NewGuid().ToString('N'))"
$app = Start-Process "$target\Juxta.exe" -PassThru
try {
    $null = $app.Handle
    for ($tries = 0; $tries -lt 60 -and -not $app.HasExited -and -not $app.MainWindowTitle; $tries++) { Start-Sleep -Milliseconds 500; $app.Refresh() }
    Assert-That 'starts' (-not $app.HasExited -and $app.MainWindowTitle)
    Assert-That "doesn't upgrade while it's running" ((Invoke-Program $Setup $install) -eq 7)
    Assert-That "doesn't uninstall while it's running" ((Invoke-Program "$target\unins000.exe" $quiet) -eq 1)
    Assert-That 'is still running' (-not $app.HasExited)
}
finally {
    if (-not $app.HasExited) { $app.Kill(); $app.WaitForExit() }
    Remove-Item $env:JUXTA_PROFILE -Recurse -Force -ErrorAction SilentlyContinue
    $env:JUXTA_PROFILE = $null
}

Set-Content "$target\old.dll" 'from an older version'
Assert-That 'upgrades' ((Invoke-Program $Setup $install) -eq 0)
Assert-That 'deletes files of the older version' (-not (Test-Path "$target\old.dll"))
Assert-That 'is on PATH once' ((Get-RawPath) -ceq "$before;$target\bin")

Assert-That 'uninstalls' ((Invoke-Program "$target\unins000.exe" $quiet) -eq 0)
for ($tries = 0; $tries -lt 20 -and (Test-Path $target); $tries++) { Start-Sleep -Milliseconds 500 }
foreach ($path in $target, "$software\Classes\.juxta", "$software\Classes\Juxta.Comparison", "$menu\Juxta.lnk") {
    Assert-That "removes $path" (-not (Test-Path $path))
}
Assert-That 'leaves PATH as it was' ((Get-RawPath) -ceq $before)
