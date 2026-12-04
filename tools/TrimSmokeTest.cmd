@echo off
setlocal

if "%~1"=="" (
  dotnet run --project "%~dp0TrimCheck.csproj" -- --smoke "%~dp0..\out\AchievementsBooster.zip"
) else (
  dotnet run --project "%~dp0TrimCheck.csproj" -- --smoke %*
)
exit /b %errorlevel%
