# Gera o executável em dist\LgAcTray.exe.
#
#   .\scripts\publicar.ps1                 um .exe pequeno (~0,3 MB) que usa o .NET 10 Desktop Runtime instalado
#   .\scripts\publicar.ps1 -Autocontido    um .exe que roda sem o .NET instalado (~70 MB)
#   .\scripts\publicar.ps1 -EmbutirIcone   com o ícone no .exe (o Kaspersky pode marcar como suspeito)

param(
    [switch]$Autocontido,
    [switch]$EmbutirIcone
)

$ErrorActionPreference = 'Stop'
$raiz = Split-Path -Parent $PSScriptRoot
$projeto = Join-Path $raiz 'src\LgAcTray\LgAcTray.csproj'
$saida = Join-Path $raiz 'dist'

$argumentos = @(
    'publish', $projeto,
    '-c', 'Release',
    '-r', 'win-x64',
    '-o', $saida,
    '-p:PublishSingleFile=true',
    '-p:DebugType=none',
    "-p:EmbutirIcone=$($EmbutirIcone.IsPresent.ToString().ToLower())"
)
if ($Autocontido) {
    $argumentos += @('--self-contained', 'true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
} else {
    $argumentos += @('--self-contained', 'false')
}

if (Test-Path $saida) { Remove-Item -Recurse -Force $saida }
& dotnet @argumentos
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou ($LASTEXITCODE)" }

$exe = Join-Path $saida 'LgAcTray.exe'
'{0}  ({1:N1} MB)' -f $exe, ((Get-Item $exe).Length / 1MB)
