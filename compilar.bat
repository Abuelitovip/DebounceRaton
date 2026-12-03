@echo off
setlocal
cd /d "%~dp0"

rem Compila DebounceRaton.exe con el compilador C# que trae Windows (.NET Framework 4).
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo No se encuentra csc.exe. Hace falta .NET Framework 4, que viene con Windows 10 y 11.
    pause
    exit /b 1
)

tasklist /fi "imagename eq DebounceRaton.exe" 2>nul | find /i "DebounceRaton.exe" >nul
if not errorlevel 1 (
    echo DebounceRaton esta abierto. Cierralo con clic derecho en el icono de la bandeja ^> Salir
    echo y vuelve a ejecutar este archivo.
    pause
    exit /b 1
)

echo Compilando DebounceRaton.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /out:DebounceRaton.exe DebounceRaton.cs
if errorlevel 1 (
    echo.
    echo Ha fallado la compilacion.
    pause
    exit /b 1
)

echo.
echo Listo: %~dp0DebounceRaton.exe
pause
