@echo off
setlocal EnableDelayedExpansion
cd /d "%~dp0"

rem Compila DebounceRaton.exe con el compilador C# que trae Windows (.NET Framework 4).
rem Builds DebounceRaton.exe with the C# compiler included in Windows (.NET Framework 4).
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo No se encuentra csc.exe. Hace falta .NET Framework 4, que viene con Windows 10 y 11.
    echo csc.exe not found. .NET Framework 4 is required, it is included in Windows 10 and 11.
    pause
    exit /b 1
)

tasklist /fi "imagename eq DebounceRaton.exe" 2>nul | find /i "DebounceRaton.exe" >nul
if not errorlevel 1 (
    echo DebounceRaton esta abierto. Cierralo con clic derecho en el icono de la bandeja ^> Salir
    echo y vuelve a ejecutar este archivo.
    echo DebounceRaton is running. Exit it from the tray icon, right-click ^> Exit, and run this file again.
    pause
    exit /b 1
)

rem Mete cada idiomas\xx.txt dentro del .exe / Embed every idiomas\xx.txt in the .exe
set "RES="
set "LANGS="
for %%f in (idiomas\*.txt) do (
    set "RES=!RES! /resource:idiomas\%%~nxf,lang.%%~nf.txt"
    set "LANGS=!LANGS! %%~nf"
)

rem Icono del .exe / Exe icon
set "ICON="
if exist icono.ico set "ICON=/win32icon:icono.ico"

echo Compilando / Compiling DebounceRaton.exe ...
echo Idiomas / Languages:!LANGS!
"%CSC%" /nologo /target:winexe /optimize+ /out:DebounceRaton.exe !ICON! !RES! DebounceRaton.cs
if errorlevel 1 (
    echo.
    echo Ha fallado la compilacion. / Build failed.
    pause
    exit /b 1
)

echo.
echo Listo / Done: %~dp0DebounceRaton.exe
pause
