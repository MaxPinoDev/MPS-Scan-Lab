@echo off
rem ============================================================
rem  Compila MPS Scan Lab sin SDK ni NuGet:
rem  usa el csc de Roslyn (VS Build Tools) + .NET Framework 4.8.
rem ============================================================
setlocal

set CSC="C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
set REF=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
set WPFB=%REF%\WPF
set OUT=%~dp0bin

if not exist "%OUT%" mkdir "%OUT%"

%CSC% -nologo -target:winexe -platform:anycpu -optimize+ -langversion:latest ^
  -define:TRACE ^
  -out:"%OUT%\MPSScanLab.exe" ^
  -win32icon:"%~dp0assets\app.ico" ^
  -resource:"%~dp0assets\app.ico" ^
  -r:"%WPFB%\PresentationFramework.dll" ^
  -r:"%WPFB%\PresentationCore.dll" ^
  -r:"%WPFB%\WindowsBase.dll" ^
  -r:"%REF%\System.Xaml.dll" ^
  -r:"%REF%\System.dll" ^
  -r:"%REF%\System.Core.dll" ^
  -r:"%REF%\Microsoft.CSharp.dll" ^
  -r:"%REF%\System.Windows.Forms.dll" ^
  "%~dp0src\*.cs" ^
  "%~dp0src\Core\*.cs" ^
  "%~dp0src\Services\*.cs" ^
  "%~dp0src\UI\*.cs"

if %ERRORLEVEL% NEQ 0 (
  echo.
  echo *** Error de compilacion ***
  exit /b 1
)

echo.
echo Compilado: %OUT%\MPSScanLab.exe
endlocal
