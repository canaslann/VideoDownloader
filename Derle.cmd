@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo Windows C# compiler not found.
    exit /b 1
)
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /codepage:65001 /r:System.Net.Http.dll /r:System.Web.Extensions.dll /out:VideoDownloader.exe src\*.cs
exit /b %errorlevel%
