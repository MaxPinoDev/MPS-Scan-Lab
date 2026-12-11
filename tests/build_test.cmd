@echo off
rem Compila el test de consola del auto-recorte.
setlocal

set CSC="C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
set REF=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
set WPFB=%REF%\WPF
set OUT=%~dp0bin\test

if not exist "%OUT%" mkdir "%OUT%"

%CSC% -nologo -target:exe -platform:anycpu -langversion:latest ^
  -out:"%OUT%\TestAutoCrop.exe" ^
  -r:"%WPFB%\PresentationCore.dll" ^
  -r:"%WPFB%\WindowsBase.dll" ^
  "%~dp0TestAutoCrop.cs" ^
  "%~dp0..\src\Core\Models.cs" ^
  "%~dp0..\src\Services\ImageService.cs"

if %ERRORLEVEL% NEQ 0 (
  echo *** Error de compilacion del test ***
  exit /b 1
)

"%OUT%\TestAutoCrop.exe"
endlocal
