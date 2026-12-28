@echo off
rem Baut die Zip-Datei zum Weitergeben. Nur feste Bestandteile, nie Verlauf, Protokoll, Einstellungen oder Modelle.
cd /d "%~dp0.."
call .\bauen.cmd || exit /b 1
rmdir /s /q "%TEMP%\npspaket" 2>nul
mkdir "%TEMP%\npspaket\Nobatz-Prompt-Studio"
for %%f in (Nobatz-Prompt-Studio.exe LIESMICH.txt LIZENZEN.txt LICENSE.txt bauen.cmd) do copy /y "%%f" "%TEMP%\npspaket\Nobatz-Prompt-Studio\" >nul
for %%d in (app quelle) do xcopy /e /i /q /y "%%d" "%TEMP%\npspaket\Nobatz-Prompt-Studio\%%d" >nul
"%SystemRoot%\System32\tar.exe" -a -c -f "..\Nobatz-Prompt-Studio-1.0.zip" -C "%TEMP%\npspaket" Nobatz-Prompt-Studio
rmdir /s /q "%TEMP%\npspaket"
