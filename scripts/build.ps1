<#
.SYNOPSIS
Builds Juxta for Windows into build\Juxta, a folder that runs from anywhere with nothing to install first.
.PARAMETER Install
Also installs it for you, with the install.ps1 that goes in the folder.
.PARAMETER Zip
Also makes the ZIP for a release, and prints its SHA-256.
#>
param([ValidateSet('x64', 'arm64')] [string]$Arch = 'x64', [switch]$Install, [switch]$Zip)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot
$output = Join-Path $root 'build\Juxta'

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) { throw 'The .NET 10 SDK is needed: https://dotnet.microsoft.com/download' }
if (Get-Process | Where-Object { $_.Path -like "$output\*" }) { throw "Juxta is running from $output. Close it, then try again." }
if (Test-Path $output) { Remove-Item $output -Recurse -Force }
$runtime = "win-$Arch"

function Publish([string]$Project, [string]$Folder, [string[]]$Options) {
    & $dotnet publish (Join-Path $root "src\$Project") -c Release -r $runtime -o $Folder --nologo -v quiet @Options
    if ($LASTEXITCODE) { throw "$Project didn't build." }
}
Publish 'Juxta' $output @('--self-contained', '-p:DebugType=none')
# One file each, with .NET inside.
foreach ($tool in 'juxta-launcher', 'juxta-diff') {
    Publish $tool (Join-Path $output 'bin') @('--self-contained', '-p:DebugType=none')
}
Copy-Item (Join-Path $PSScriptRoot 'install.ps1'), (Join-Path $root 'LICENSE') $output
Write-Host "Built $output"
if ($Zip) {
    $version = (Get-Item (Join-Path $output 'Juxta.exe')).VersionInfo.ProductVersion
    $file = Join-Path $root "build\Juxta-Windows-$version-$Arch.zip"
    if (Test-Path $file) { Remove-Item $file }
    # Compress-Archive takes minutes and writes paths the wrong way round.
    & "$env:SystemRoot\System32\tar.exe" -a -c -f $file -C (Split-Path $output) Juxta
    if ($LASTEXITCODE) { throw "The ZIP couldn't be made." }
    Write-Host "Made $file`nSHA-256: $((Get-FileHash $file).Hash.ToLowerInvariant())"
}
if ($Install) { & (Join-Path $output 'install.ps1') }
