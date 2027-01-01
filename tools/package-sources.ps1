# Fabrique le pack développeur : code source + installateur + scripts + guide, dans
#   dist\GameAudioFollow-<version>-sources.zip
# Les sorties de compilation, données de test et rapports de diagnostic (qui contiennent la liste audio
# d'un PC) ne sont PAS inclus.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

# Version : celle de package.ps1 ; package.ps1 compile aussi l'appli et l'installateur.
$version = ([regex]::Match([IO.File]::ReadAllText((Join-Path $root 'package.ps1')), "\`$version\s*=\s*'([^']+)'")).Groups[1].Value
if (-not $version) { throw 'Version introuvable dans package.ps1.' }
powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'package.ps1') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'package.ps1 a échoué.' }

$name  = "GameAudioFollow-$version-sources"
$stage = Join-Path $root "dist\$name"
$zip   = Join-Path $root "dist\$name.zip"
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

foreach ($folder in 'src', 'setup', 'tools', 'res', 'dist-files') {
    Copy-Item -Recurse (Join-Path $root $folder) (Join-Path $stage $folder)
}
New-Item -ItemType Directory -Force (Join-Path $stage 'test') | Out-Null
Copy-Item (Join-Path $root 'test\*.cs') (Join-Path $stage 'test')
foreach ($file in 'build.bat', 'package.ps1', 'tests.ps1', 'README.md', 'DEVELOPPEUR.md', '.gitignore') {
    Copy-Item (Join-Path $root $file) $stage
}
New-Item -ItemType Directory -Force (Join-Path $stage 'installateur') | Out-Null
Copy-Item (Join-Path $root "dist\GameAudioFollow-Setup-$version.exe") (Join-Path $stage 'installateur')
Copy-Item (Join-Path $root 'dist-files\LISEZ-MOI.txt') (Join-Path $stage 'installateur')

Compress-Archive -Path $stage -DestinationPath $zip
Get-Item $zip | Select-Object Name, Length
