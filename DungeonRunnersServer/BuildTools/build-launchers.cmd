@echo off
setlocal
if exist "%LOCALAPPDATA%\Microsoft\Dotnet-11-x64\dotnet.exe" set "PATH=%LOCALAPPDATA%\Microsoft\Dotnet-11-x64;%PATH%"
cd /d "%~dp0.."
set "distributionScratch=%~dp0..\..\Temp\distribution-build"

dotnet publish BuildTools\launcher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:AssemblyName=Build --artifacts-path "%distributionScratch%\artifacts" -o "%distributionScratch%\launchers"
if errorlevel 1 (
    echo Build.exe publish failed.
    exit /b 1
)
copy /y "%distributionScratch%\launchers\Build.exe" Build.exe >nul

dotnet publish DungeonRunnersServer.csproj -c Release -r win-x64 --self-contained true -p:UseSharedCompilation=false -p:PublishSingleFile=true -p:AssemblyName=Server --artifacts-path "%distributionScratch%\artifacts" -o "%distributionScratch%\server"
if errorlevel 1 (
    echo Server.exe publish failed.
    exit /b 1
)
copy /y "%distributionScratch%\server\Server.exe" Server.exe >nul

echo Created Build.exe and Server.exe in "%cd%".
endlocal
