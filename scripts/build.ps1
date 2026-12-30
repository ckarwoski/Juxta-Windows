<#
.SYNOPSIS
Builds Juxta for Windows into build\Juxta, a folder that runs from anywhere with nothing to install first.
.PARAMETER Install
Also copies it to %LOCALAPPDATA%\Programs\Juxta, adds it to the Start menu, opens .juxta files with it, and puts
juxta and juxta-diff on your PATH. For the current user only; no administrator rights needed.
.PARAMETER Uninstall
Undoes -Install. Settings stay in %LOCALAPPDATA%\Juxta.
#>
param([ValidateSet('x64', 'arm64')] [string]$Arch = 'x64', [switch]$Install, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot
$output = Join-Path $root 'build\Juxta'
$target = Join-Path $env:LOCALAPPDATA 'Programs\Juxta'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Juxta.lnk'
$classes = 'HKCU:\Software\Classes'
$type = 'Juxta.Comparison'

# Read and written unexpanded, so entries like %USERPROFILE%\bin stay as they are.
function Set-UserPath([string]$Folder, [bool]$Add) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
    $old = [string]$key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
    $entries = @($old -split ';' | Where-Object { $_ -and $_ -ne $Folder })
    if ($Add) { $entries += $Folder }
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

function Assert-NotRunning {
    if (Get-Process Juxta -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $target 'Juxta.exe') }) {
        throw 'Juxta is running. Close it, then try again.'
    }
}

if ($Uninstall) {
    Assert-NotRunning
    foreach ($path in $target, $shortcut, "$classes\$type") { if (Test-Path $path) { Remove-Item $path -Recurse -Force } }
    if (Test-Path "$classes\.juxta") {
        if ((Get-Item "$classes\.juxta").GetValue('') -eq $type) { Remove-Item "$classes\.juxta" -Recurse -Force }
    }
    Set-UserPath (Join-Path $target 'bin') $false
    Update-Associations
    Write-Host 'Juxta was removed.'
    return
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) { throw 'The .NET 10 SDK is needed: https://dotnet.microsoft.com/download' }
if (Test-Path $output) { Remove-Item $output -Recurse -Force }
$runtime = "win-$Arch"

function Publish([string]$Project, [string]$Folder, [string[]]$Options) {
    & $dotnet publish (Join-Path $root "src\$Project") -c Release -r $runtime -o $Folder --nologo -v quiet @Options
    if ($LASTEXITCODE) { throw "$Project didn't build." }
}
Publish 'Juxta' $output @('--self-contained', '-p:DebugType=none')
# One file each, with .NET inside.
foreach ($tool in 'juxta-launcher', 'juxta-diff') {
    Publish $tool (Join-Path $output 'bin') @('--self-contained', '-p:PublishSingleFile=true', '-p:PublishTrimmed=true', '-p:DebugType=none')
}
Write-Host "Built $output"
if (-not $Install) { return }

Assert-NotRunning
if (Test-Path $target) { Remove-Item $target -Recurse -Force }
[void](New-Item -ItemType Directory -Force (Split-Path $target))
Copy-Item $output $target -Recurse
$exe = Join-Path $target 'Juxta.exe'
$link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.Description = 'Compare two texts side by side'
$link.Save()
[void](New-Item "$classes\$type\shell\open\command" -Force -Value "`"$exe`" `"%1`"")
Set-Item "$classes\$type" 'Juxta comparison'
[void](New-Item "$classes\$type\DefaultIcon" -Force -Value "$exe,0")
[void](New-Item "$classes\.juxta" -Force -Value $type)
Set-UserPath (Join-Path $target 'bin') $true
Update-Associations
Write-Host "Installed in $target. Open a new terminal to use juxta and juxta-diff."
