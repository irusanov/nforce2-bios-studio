@echo off
rem Builds nForce2 BIOS Studio (Release) and zips only the files it needs into the package folder. See package.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0package.ps1"
if errorlevel 1 echo Packaging failed.
pause
