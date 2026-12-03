# Gera src\LgAcTray\Assets\app.ico com o mesmo desenho do ícone da bandeja (IconRenderer.cs).
# Só é preciso rodar de novo se o desenho mudar.

$ErrorActionPreference = 'Stop'
$raiz = Split-Path -Parent $PSScriptRoot
$projeto = Join-Path $raiz 'src\LgAcTray\LgAcTray.csproj'
$ico = Join-Path $raiz 'src\LgAcTray\Assets\app.ico'

& dotnet build $projeto -c Debug -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build falhou ($LASTEXITCODE)" }
$exe = Join-Path $raiz 'src\LgAcTray\bin\Debug\net10.0-windows\LgAcTray.exe'
Start-Process -FilePath $exe -ArgumentList '--gerar-icone', "`"$ico`"" -Wait
Get-Item $ico | Select-Object FullName, Length
