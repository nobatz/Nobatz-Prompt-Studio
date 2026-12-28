@echo off
rem Baut die exe aus den Quellen. Der Compiler ist in Windows enthalten.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 /win32icon:quelle\icon.ico /out:"Nobatz-Prompt-Studio.exe" /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll quelle\Start.cs quelle\Server.cs quelle\Einrichtung.cs quelle\Neues.cs
exit /b %errorlevel%
