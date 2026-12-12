@echo off
setlocal

set "CSC64=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "CSC32=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

if exist "%CSC64%" (
    set "CSC=%CSC64%"
) else if exist "%CSC32%" (
    set "CSC=%CSC32%"
) else (
    echo Error: .NET Framework 4.x csc.exe not found.
    exit /b 1
)

echo Compiling HfsTray.cs...
"%CSC%" /nologo /target:winexe /optimize+ /out:"%~dp0HfsTray.exe" "%~dp0HfsTray.cs"
if errorlevel 1 (
    echo Build failed.
    exit /b 1
)

echo Build succeeded: %~dp0HfsTray.exe
endlocal
