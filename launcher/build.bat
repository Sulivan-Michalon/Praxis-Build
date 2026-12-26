@echo off
rem Fabrique Praxis.exe avec le compilateur C# livré avec Windows (.NET Framework 4).
setlocal
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist bin mkdir bin
"%FW%\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ /out:"bin\Praxis.exe" /r:"%FW%\System.IO.Compression.dll" /r:"%FW%\System.IO.Compression.FileSystem.dll" /r:System.Windows.Forms.dll Praxis.cs
if errorlevel 1 exit /b 1
echo Praxis.exe est dans le dossier bin.
