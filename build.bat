@echo off
rem Builds with the C# compiler included in Windows (.NET Framework 4).
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (echo .NET Framework 4 not found & exit /b 1)
if not exist bin mkdir bin
"%CSC%" -nologo -codepage:65001 -warn:4 -optimize+ -platform:anycpu -target:winexe -out:bin\KryoGUI.exe -win32icon:src\app.ico -resource:src\app.ico,app.ico -r:System.Windows.Forms.dll -r:System.Drawing.dll src\*.cs
exit /b %ERRORLEVEL%
