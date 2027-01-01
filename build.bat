@echo off
rem Compile GameAudioFollow et son installateur avec le compilateur C# fourni avec Windows
rem (.NET Framework 4.8). Aucun SDK ni package a installer.
rem   bin\GameAudioFollow.exe        l'application
rem   bin\GameAudioFollow-Setup.exe  l'installateur (contient l'application)
setlocal
set "ROOT=%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo csc.exe introuvable : %CSC%
  exit /b 1
)
if not exist "%ROOT%res\app.ico" (
  echo Generation du logo...
  powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%tools\make-icon.ps1"
  if errorlevel 1 exit /b 1
)
if not exist "%ROOT%bin" mkdir "%ROOT%bin"

"%CSC%" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ ^
  /win32manifest:"%ROOT%src\app.manifest" /win32icon:"%ROOT%res\app.ico" ^
  /resource:"%ROOT%res\app.ico",GameAudioFollow.app.ico ^
  /out:"%ROOT%bin\GameAudioFollow.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Runtime.Serialization.dll /r:System.Web.Extensions.dll ^
  /recurse:"%ROOT%src\*.cs"
if errorlevel 1 goto :fail

"%CSC%" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ ^
  /win32manifest:"%ROOT%src\app.manifest" /win32icon:"%ROOT%res\app.ico" ^
  /resource:"%ROOT%res\app.ico",app.ico ^
  /resource:"%ROOT%bin\GameAudioFollow.exe",payload.exe ^
  /out:"%ROOT%bin\GameAudioFollow-Setup.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  "%ROOT%setup\Setup.cs"
if errorlevel 1 goto :fail

echo.
echo OK : %ROOT%bin\GameAudioFollow.exe
echo OK : %ROOT%bin\GameAudioFollow-Setup.exe
exit /b 0

:fail
echo.
echo ECHEC de la compilation.
exit /b 1
