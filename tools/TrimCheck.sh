#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

if [[ "$#" -eq 0 ]]; then
  set -- "$SCRIPT_DIR/../out/AchievementsBooster.zip"
fi

exec dotnet run --project "$SCRIPT_DIR/TrimCheck.csproj" -- "$@"
