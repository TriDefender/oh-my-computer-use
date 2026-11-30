@echo off
setlocal
cd /d "%~dp0"
if not exist bin mkdir bin
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:exe /out:bin\omo-vd-mcp.exe /r:System.Web.Extensions.dll /r:System.Drawing.dll src\*.cs
exit /b %errorlevel%
