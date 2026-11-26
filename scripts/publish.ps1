<#
.SYNOPSIS
    Builds DelShot.exe into .\publish (single file, framework-dependent, ReadyToRun).

.DESCRIPTION
    The running copy is stopped first because Windows locks an executable that is in use.
    Pass -Restart to start the fresh build afterwards.

.EXAMPLE
    .\scripts\publish.ps1 -Restart
#>
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$Restart
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\DelShot\DelShot.csproj'
$output = Join-Path $root 'publish'

Get-Process DelShot -ErrorAction SilentlyContinue | Stop-Process -Force

dotnet publish $project -c $Configuration -r $Runtime --self-contained false -o $output -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$exe = Join-Path $output 'DelShot.exe'
$info = Get-Item $exe
Write-Host ("Built {0} ({1:N0} KB)" -f $info.FullName, ($info.Length / 1KB))

if ($Restart) {
    # Started through Explorer so the app is not a child of this shell
    Start-Process explorer.exe -ArgumentList "`"$exe`""
}
