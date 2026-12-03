# Generates src\LgAcTray\Assets\app.ico with the same drawing as the tray icon (IconRenderer.cs).
# Only needs to run again if the drawing changes.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\LgAcTray\LgAcTray.csproj'
$ico = Join-Path $root 'src\LgAcTray\Assets\app.ico'

& dotnet build $project -c Debug -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
$exe = Join-Path $root 'src\LgAcTray\bin\Debug\net10.0-windows\LgAcTray.exe'
Start-Process -FilePath $exe -ArgumentList '--make-icon', "`"$ico`"" -Wait
Get-Item $ico | Select-Object FullName, Length
