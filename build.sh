#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

TARGET_DIR="out"
ZIP_FILE="AchievementsBooster.zip"
SAVED_STASH=""

for tool in git dotnet zip; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    printf 'Error: %s is required.\n' "$tool" >&2
    exit 1
  fi
done

if [[ ! -f ArchiSteamFarm/ArchiSteamFarm/ArchiSteamFarm.csproj ]]; then
  printf 'Error: initialize ArchiSteamFarm with git submodule update --init --recursive.\n' >&2
  exit 1
fi

if [[ -L "$TARGET_DIR" || ( -e "$TARGET_DIR" && ! -d "$TARGET_DIR" ) ]]; then
  printf 'Error: %s must be a directory, not a file or symbolic link.\n' "$TARGET_DIR" >&2
  exit 1
fi

restore_stash() {
  local exit_code=$?
  trap - EXIT

  if [[ -n "$SAVED_STASH" ]]; then
    if git -C ArchiSteamFarm stash apply --index "$SAVED_STASH"; then
      # Never drop a stash created by another process during the build.
      if [[ "$(git -C ArchiSteamFarm rev-parse refs/stash)" == "$SAVED_STASH" ]]; then
        if ! git -C ArchiSteamFarm stash drop 'stash@{0}' >/dev/null; then
          exit_code=1
        fi
      else
        printf 'Changes restored; the build stash was kept: %s\n' "$SAVED_STASH" >&2
      fi
    else
      printf 'Error: restore ArchiSteamFarm changes manually from stash %s.\n' "$SAVED_STASH" >&2
      exit_code=1
    fi
  fi

  exit "$exit_code"
}

trap restore_stash EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

if git -C ArchiSteamFarm diff --quiet HEAD; then
  :
else
  diff_exit_code=$?
  if [[ "$diff_exit_code" -ne 1 ]]; then
    exit "$diff_exit_code"
  fi

  git -C ArchiSteamFarm stash push -m 'AchievementsBooster build' >/dev/null
  SAVED_STASH="$(git -C ArchiSteamFarm rev-parse refs/stash)"
fi

rm -rf -- "$TARGET_DIR"
dotnet publish AchievementsBooster -c Release -o "$TARGET_DIR"

cp -- README.md NOTICE.md "$TARGET_DIR/"

(
  cd -- "$TARGET_DIR"
  zip -q -r "$ZIP_FILE" . -x "$ZIP_FILE"
)

printf 'Created %s/%s\n' "$TARGET_DIR" "$ZIP_FILE"
