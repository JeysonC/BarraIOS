@echo off
cd /d "%~dp0"
echo Compilando BarraIOS...
taskkill /im BarraIOS.exe /f >nul 2>&1
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
"%CSC%" /nologo /target:winexe /optimize+ /out:BarraIOS.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll BarraIOS.cs Dock.cs
if errorlevel 1 (
  echo.
  echo Hubo un error al compilar.
  pause
  exit /b 1
)
echo Listo! Abriendo la barra...
start "" "%~dp0BarraIOS.exe"
