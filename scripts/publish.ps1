# Builds the executable into dist\LgAcTray.exe.
#
#   .\scripts\publish.ps1                  a small .exe (~0.3 MB) that uses the installed .NET 10 Desktop Runtime
#   .\scripts\publish.ps1 -SelfContained   an .exe that runs without .NET installed (~70 MB)
#   .\scripts\publish.ps1 -EmbedIcon       with the icon in the .exe (Kaspersky may flag it as suspicious)

param(
    [switch]$SelfContained,
    [switch]$EmbedIcon
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\LgAcTray\LgAcTray.csproj'
$output = Join-Path $root 'dist'

$arguments = @(
    'publish', $project,
    '-c', 'Release',
    '-r', 'win-x64',
    '-o', $output,
    '-p:PublishSingleFile=true',
    '-p:DebugType=none',
    "-p:EmbedIcon=$($EmbedIcon.IsPresent.ToString().ToLower())"
)
if ($SelfContained) {
    $arguments += @('--self-contained', 'true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
} else {
    $arguments += @('--self-contained', 'false')
}

if (Test-Path $output) { Remove-Item -Recurse -Force $output }
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

$exe = Join-Path $output 'LgAcTray.exe'
'{0}  ({1:N1} MB)' -f $exe, ((Get-Item $exe).Length / 1MB)
