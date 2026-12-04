@echo off
setlocal

set "repo=%~dp0.."

if "%~1"=="" (
  dotnet run --project "%~dp0TrimCheck.csproj" -- "%repo%\out\AchievementsBooster.zip"
) else (
  dotnet run --project "%~dp0TrimCheck.csproj" -- %*
)
exit /b %errorlevel%
