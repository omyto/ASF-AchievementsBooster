@echo off
setlocal

pushd "%~dp0" || exit /b 1

set "TARGET_DIR=out"
set "ZIP_FILE=AchievementsBooster.zip"
set "BUILD_EXIT_CODE=1"
set "RESTORE_STASH="

if exist "%TARGET_DIR%" if not exist "%TARGET_DIR%\NUL" (
  echo Error: "%TARGET_DIR%" is a file. Move or remove it before building. 1>&2
  goto finish
)

git -C ArchiSteamFarm diff --quiet HEAD
if errorlevel 2 goto finish
if errorlevel 1 (
  git -C ArchiSteamFarm stash push >nul || goto finish
  set "RESTORE_STASH=1"
)

if exist "%TARGET_DIR%\NUL" (
  rmdir /s /q "%TARGET_DIR%"
  if exist "%TARGET_DIR%" goto finish
)

dotnet publish AchievementsBooster -c Release -o "%TARGET_DIR%" || goto finish

copy /y "README.md" "%TARGET_DIR%\README.md" >nul || goto finish
copy /y "NOTICE.md" "%TARGET_DIR%\NOTICE.md" >nul || goto finish

pushd "%TARGET_DIR%" || goto finish
tar -a -c -f "../%ZIP_FILE%" *
set "ZIP_EXIT_CODE=%ERRORLEVEL%"
popd
if not "%ZIP_EXIT_CODE%"=="0" goto finish

move /y "%ZIP_FILE%" "%TARGET_DIR%\%ZIP_FILE%" >nul || goto finish
set "BUILD_EXIT_CODE=0"

:finish
if defined RESTORE_STASH (
  git -C ArchiSteamFarm stash pop >nul || set "BUILD_EXIT_CODE=1"
)
popd
exit /b %BUILD_EXIT_CODE%
