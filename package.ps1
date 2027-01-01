# Compile puis prépare ce qu'on envoie au testeur :
#   dist\GameAudioFollow-Setup-<version>.exe   l'installateur seul
#   dist\GameAudioFollow-<version>.zip         l'installateur + LISEZ-MOI.txt
$ErrorActionPreference = 'Stop'
$version = '0.8.0-beta'
$root    = $PSScriptRoot
$dist    = Join-Path $root 'dist'
$setup   = Join-Path $dist "GameAudioFollow-Setup-$version.exe"
$stage   = Join-Path $dist "GameAudioFollow-$version"
$zip     = Join-Path $dist "GameAudioFollow-$version.zip"

cmd /c "`"$root\build.bat`""
if ($LASTEXITCODE -ne 0) { throw 'Compilation échouée.' }

New-Item -ItemType Directory -Force $dist | Out-Null
foreach ($old in $setup, $zip) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force } }
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

Copy-Item (Join-Path $root 'bin\GameAudioFollow-Setup.exe') $setup
Copy-Item $setup $stage
# Le LISEZ-MOI en CRLF et UTF-8 avec BOM pour le Bloc-notes.
$text = [IO.File]::ReadAllText((Join-Path $root 'dist-files\LISEZ-MOI.txt')) -replace "`r?`n", "`r`n"
[IO.File]::WriteAllText((Join-Path $stage 'LISEZ-MOI.txt'), $text, (New-Object Text.UTF8Encoding $true))

Compress-Archive -Path $stage -DestinationPath $zip
Get-Item $setup, $zip | Select-Object Name, Length
