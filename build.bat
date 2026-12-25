@echo off
rem Builds nForce2 BIOS Studio. Needs the .NET SDK (dotnet) or Visual Studio 2019 16.3+ with the .NET desktop workload.
rem Output: src\NF2BiosTool\bin\Release\net48\nForce2BiosStudio.exe (with the Library folder next to it)
where dotnet >nul 2>nul
if %errorlevel%==0 (
    dotnet build "%~dp0NF2BiosTool.sln" -c Release
) else (
    msbuild "%~dp0NF2BiosTool.sln" /restore /p:Configuration=Release
)
