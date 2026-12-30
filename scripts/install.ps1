<#
.SYNOPSIS
Installs the copy of Juxta this script is in: copies it to %LOCALAPPDATA%\Programs\Juxta, adds it to the Start menu,
opens .juxta files with it, and puts juxta and juxta-diff on your PATH. For the current user only; no administrator
rights needed. Run it again from a newer copy to update.
.PARAMETER Uninstall
Undoes that. Settings stay in %LOCALAPPDATA%\Juxta.
#>
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'

$target = Join-Path $env:LOCALAPPDATA 'Programs\Juxta'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Juxta.lnk'
$classes = 'HKCU:\Software\Classes'
$type = 'Juxta.Comparison'

# Read and written unexpanded, so entries like %USERPROFILE%\bin stay as they are.
function Set-UserPath([string]$Folder, [bool]$Add) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
    $old = [string]$key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
    # Everything else stays exactly as it was, blank entries included.
    $entries = @($old -split ';' | Where-Object { $_ -ne $Folder })
    if ($Add) { $entries = @($entries | Where-Object { $old }) + $Folder }
    $new = $entries -join ';'
    if ($new -ne $old) {
        $key.SetValue('Path', $new, 'ExpandString')
        # Setting any variable this way tells running programs that the environment changed.
        [Environment]::SetEnvironmentVariable('JUXTA_PATH_CHANGED', $null, 'User')
    }
    $key.Close()
}

function Update-Associations {
    Add-Type -Namespace Juxta -Name Shell -MemberDefinition '[DllImport("shell32.dll")] public static extern void SHChangeNotify(int id, uint flags, IntPtr a, IntPtr b);'
    [Juxta.Shell]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
}

# Files in use can't be deleted, and finding out halfway would leave half of Juxta.
function Assert-NotRunning {
    $running = @(Get-Process | Where-Object { $_.Path -like "$target\*" } | ForEach-Object { "$($_.Name).exe" } | Select-Object -Unique)
    if ($running) { throw "$($running -join ' and ') is running. Close it, then try again." }
}

if ($Uninstall) {
    Assert-NotRunning
    foreach ($path in $shortcut, "$classes\$type") { if (Test-Path $path) { Remove-Item $path -Recurse -Force } }
    if (Test-Path "$classes\.juxta") {
        if ((Get-Item "$classes\.juxta").GetValue('') -eq $type) { Remove-Item "$classes\.juxta" -Recurse -Force }
    }
    Set-UserPath (Join-Path $target 'bin') $false
    Update-Associations
    # Last, since a terminal that's in the folder keeps it from being deleted, though not the files in it.
    Set-Location $env:LOCALAPPDATA
    [Environment]::CurrentDirectory = $env:LOCALAPPDATA
    if (Test-Path $target) { Remove-Item $target -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path $target) { Write-Warning "Some of $target is still in use. Close what's using it, such as a terminal, then delete the folder." }
    Write-Host 'Juxta was removed.'
    return
}

if (-not (Test-Path (Join-Path $PSScriptRoot 'Juxta.exe'))) { throw "Run the install.ps1 that's next to Juxta.exe; scripts\build.ps1 -Install does that." }
if ($PSScriptRoot -eq $target) { throw 'This copy is the installed one already.' }
Assert-NotRunning
if (Test-Path $target) { Remove-Item $target -Recurse -Force }
[void](New-Item -ItemType Directory -Force (Split-Path $target))
Copy-Item $PSScriptRoot $target -Recurse
$exe = Join-Path $target 'Juxta.exe'
$link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.Description = 'Compare two texts side by side'
$link.Save()
[void](New-Item "$classes\$type\shell\open\command" -Force -Value "`"$exe`" `"%1`"")
Set-Item "$classes\$type" 'Juxta comparison'
[void](New-Item "$classes\$type\DefaultIcon" -Force -Value "`"$exe`",0")
[void](New-Item "$classes\.juxta" -Force -Value $type)
Set-UserPath (Join-Path $target 'bin') $true
Update-Associations
Write-Host "Installed in $target. Open a new terminal to use juxta and juxta-diff."
