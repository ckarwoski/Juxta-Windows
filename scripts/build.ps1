<#
.SYNOPSIS
Builds Juxta for Windows into build\Juxta, a folder that runs from anywhere with nothing to install first.
.PARAMETER Zip
Also makes the ZIP for a release, and prints its SHA-256.
.PARAMETER Installer
Also makes the installer, and prints its SHA-256. Needs Inno Setup 7.
.PARAMETER Install
Makes the installer and installs Juxta for you with it.
.PARAMETER Locked
Stops if the packages aren't exactly the ones in the packages.lock.json files, instead of updating those. For releases.
.PARAMETER InnoSetup
The folder Inno Setup is in, if it isn't one of the usual ones.
#>
param([ValidateSet('x64', 'arm64')] [string]$Arch = 'x64', [switch]$Zip, [switch]$Installer, [switch]$Install, [switch]$Locked, [string]$InnoSetup)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot
$output = Join-Path $root 'build\Juxta'

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) { throw 'The .NET 10 SDK is needed: https://dotnet.microsoft.com/download' }
if ($Installer -or $Install) {
    $folders = if ($InnoSetup) { $InnoSetup } else {
        "$env:LOCALAPPDATA\Programs\Inno Setup 7", "$env:ProgramFiles\Inno Setup 7", "${env:ProgramFiles(x86)}\Inno Setup 7"
    }
    $iscc = $folders | ForEach-Object { Join-Path $_ 'ISCC.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 7 is needed: https://jrsoftware.org/isdl.php' }
}
if (Get-Process | Where-Object { $_.Path -like "$output\*" }) { throw "Juxta is running from $output. Close it, then try again." }
if (Test-Path $output) { Remove-Item $output -Recurse -Force }
$runtime = "win-$Arch"

function Publish([string]$Project, [string]$Folder, [string[]]$Options) {
    if ($Locked) { $Options += '-p:RestoreLockedMode=true' }
    & $dotnet publish (Join-Path $root "src\$Project") -c Release -r $runtime -o $Folder --nologo -v quiet @Options
    if ($LASTEXITCODE) { throw "$Project didn't build." }
}
Publish 'Juxta' $output @('--self-contained', '-p:DebugType=none')
# One file each, with .NET inside. Not Juxta itself: as one file, it would unpack its DLLs into %TEMP% and run them there.
foreach ($tool in 'juxta-launcher', 'juxta-diff') {
    Publish $tool (Join-Path $output 'bin') @('--self-contained', '-p:DebugType=none')
}

# WinUI's own texts in 85 other languages; Juxta is in English only. en-us has to stay: without it, WinUI crashes at the start.
Get-ChildItem $output -Directory | Where-Object { $_.Name -ne 'en-us' } | ForEach-Object {
    $files = @(Get-ChildItem $_.FullName -Recurse -File)
    if ($files -and -not ($files | Where-Object { $_.Extension -ne '.mui' })) { Remove-Item $_.FullName -Recurse -Force }
}
if (-not (Get-ChildItem (Join-Path $output 'en-us') -Filter *.mui -ErrorAction SilentlyContinue)) { throw "WinUI's en-us files are missing, and Juxta can't start without them." }
# Only for writing .NET crash dumps.
Remove-Item (Join-Path $output 'createdump.exe') -ErrorAction SilentlyContinue

# The licenses and notices of everything in the folder that isn't Juxta's, taken from the packages that were used.
function Write-Notices {
    # It can print other lines too, such as a welcome the first time.
    $packages = & $dotnet nuget locals global-packages --list | Where-Object { $_ -match '^global-packages:' }
    if ($LASTEXITCODE -or -not $packages) { throw "NuGet's package folder wasn't found." }
    $packages = (@($packages)[0] -replace '^global-packages:').Trim()
    $used = [ordered]@{}
    $libraries = (Get-Content (Join-Path $output 'Juxta.deps.json') -Raw | ConvertFrom-Json).libraries.PSObject.Properties.Name
    foreach ($library in $libraries -match '^runtimepack\.Microsoft\.NETCore') {
        $name, $version = $library -replace '^runtimepack\.', '' -split '/'
        $used[$name] = $version
    }
    $lock = Get-Content (Join-Path $root 'src\Juxta\packages.lock.json') -Raw | ConvertFrom-Json
    # The packages for every PC, and those only for this kind. The two commands have none of their own.
    foreach ($framework in $lock.dependencies.PSObject.Properties | Where-Object { $_.Name -notlike '*/*' -or $_.Name -like "*/$runtime" }) {
        foreach ($package in $framework.Value.PSObject.Properties) {
            # Build tools aren't in the folder.
            if ($package.Value.resolved -and $package.Name -notlike '*.BuildTools*') { $used[$package.Name] = $package.Value.resolved }
        }
    }
    $text = [Text.StringBuilder]::new([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'notices.txt')))
    $files = foreach ($name in $used.Keys) {
        $folder = Join-Path $packages "$name\$($used[$name])".ToLowerInvariant()
        $found = @(Get-ChildItem $folder -File | Where-Object { $_.Name -match '^(license|notice|third-party-notices)\.txt$' })
        # Win2D's package has none, so notices.txt does.
        if (-not $found -and $name -ne 'Microsoft.Graphics.Win2D') { throw "$name has no license file. Add its license to scripts\notices.txt." }
        $found | ForEach-Object { [pscustomobject]@{ Package = "$name $($used[$name])"; Path = $_.FullName; Hash = (Get-FileHash $_.FullName).Hash } }
    }
    # Several of Microsoft's packages have the same ones.
    foreach ($same in $files | Group-Object Hash) {
        $line = '=' * 80
        [void]$text.Append("`n$line`n$($same.Group.Package -join "`n")`n$line`n`n$([IO.File]::ReadAllText($same.Group[0].Path).Trim())`n")
    }
    [IO.File]::WriteAllText((Join-Path $output 'THIRD-PARTY-NOTICES.txt'), ($text.ToString() -replace "`r?`n", "`r`n"), [Text.UTF8Encoding]::new($true))
}
Write-Notices
Copy-Item (Join-Path $root 'LICENSE') $output
Write-Host "Built $output"

$info = (Get-Item (Join-Path $output 'Juxta.exe')).VersionInfo
$version = $info.ProductVersion
function Write-Made([string]$File) { Write-Host "Made $File`nSHA-256: $((Get-FileHash $File).Hash.ToLowerInvariant())" }
if ($Zip) {
    $file = Join-Path $root "build\Juxta-Windows-$version-$Arch.zip"
    if (Test-Path $file) { Remove-Item $file }
    # Compress-Archive takes minutes and writes paths the wrong way round.
    & "$env:SystemRoot\System32\tar.exe" -a -c -f $file -C (Split-Path $output) Juxta
    if ($LASTEXITCODE) { throw "The ZIP couldn't be made." }
    Write-Made $file
}
if ($Installer -or $Install) {
    & $iscc /Q "/DVersion=$version" "/DFileVersion=$($info.FileVersion)" "/DCopyright=$($info.LegalCopyright)" "/DArch=$Arch" "/DSource=$output" (Join-Path $PSScriptRoot 'juxta.iss')
    if ($LASTEXITCODE) { throw "The installer couldn't be made." }
    $setup = Join-Path $root "build\Juxta-Windows-$version-$Arch-setup.exe"
    Write-Made $setup
    if ($Install) {
        $process = Start-Process $setup '/SILENT' -PassThru -Wait
        if ($process.ExitCode) { throw "Juxta wasn't installed (exit code $($process.ExitCode)). If it's running, close it and try again." }
        Write-Host 'Installed. Open a new terminal to use juxta and juxta-diff.'
    }
}
