# Compile les bancs de test dans test\out (et les lance si demandé).
#   powershell -ExecutionPolicy Bypass -File tests.ps1                 -> compile tout
#   powershell -ExecutionPolicy Bypass -File tests.ps1 -Run VolumeTest -> compile puis lance un banc
# Plusieurs bancs utilisent des noms de périphériques du PC d'origine (Sonar, HD60 X) :
# voir DEVELOPPEUR.md, section "Tests", avant de les lancer sur un autre PC.
param([string]$Run)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out  = Join-Path $root 'test\out'
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force $out | Out-Null

if (-not (Test-Path (Join-Path $root 'bin\GameAudioFollow.exe'))) {
    cmd /c "`"$root\build.bat`""
    if ($LASTEXITCODE -ne 0) { throw 'Compilation de l''application échouée.' }
}

$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
        '/r:System.Runtime.Serialization.dll', '/r:System.Web.Extensions.dll'
$app  = Get-ChildItem -Recurse (Join-Path $root 'src') -Filter *.cs |
        Where-Object { $_.Name -notin 'Program.cs', 'AssemblyInfo.cs' } | ForEach-Object FullName
$icon = '/resource:' + (Join-Path $root 'res\app.ico') + ',GameAudioFollow.app.ico'

function Build([string]$name, [string[]]$extra, [string]$target = 'exe', [string]$main = $null) {
    $cscArgs = @('/nologo', '/nowarn:649', '/codepage:65001', '/platform:x64', "/target:$target",
              "/out:$(Join-Path $out "$name.exe")") + $refs + $extra
    if ($main) { $cscArgs += "/main:$main" }
    & $csc @cscArgs
    if ($LASTEXITCODE -ne 0) { throw "Compilation de $name échouée." }
    Write-Host "OK  test\out\$name.exe"
}

# Faux processus audio (silencieux)
Build 'fakeapp'    @((Join-Path $root 'test\fakeapp.cs'))
Build 'fakeplayer' @((Join-Path $root 'test\fakeplayer.cs'))

# Bancs qui utilisent le moteur de l'application
foreach ($bench in 'SourcesTest', 'ModeTest', 'VolumeTest', 'MigrationTest', 'GoXlrTest', 'FaderMemoryTest') {
    Build $bench (@((Join-Path $root "test\$bench.cs")) + $app)
}
Build 'FeatureTest' (@($icon, (Join-Path $root 'test\FeatureTest.cs')) + $app)
Build 'UiShot' (@($icon, (Join-Path $root 'test\UiShot.cs')) + $app) 'exe' 'UiShot'

# Sondes (fichiers d'interop seulement)
$interop = @('Interop\CoreAudio.cs', 'Interop\NativeMethods.cs', 'Interop\AudioPolicyConfig.cs', 'Audio\AudioDevices.cs') |
           ForEach-Object { Join-Path $root "src\$_" }
Build 'ListenProbe' @((Join-Path $root 'test\ListenProbe.cs'), (Join-Path $root 'src\Interop\CoreAudio.cs'))
Build 'ListenTest'  (@((Join-Path $root 'test\ListenTest.cs')) + $interop)
Build 'RouteProbe'  (@((Join-Path $root 'test\RouteProbe.cs')) + $interop)
Build 'VolProbe'    (@((Join-Path $root 'test\VolProbe.cs')) + $interop)

if ($Run) {
    Write-Host ""
    Write-Host "=== $Run ==="
    & (Join-Path $out "$Run.exe")
}
