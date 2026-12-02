#!/usr/bin/env bash
# Builds the React UI and publishes the standalone Windows exe to ./publish/MelvorIICompanion.exe.
# Works from WSL/Linux (cross-publish) or Git Bash on Windows.
# Run it (`tools/publish.sh`); sourcing also works and leaves your shell options untouched.

# BASH_SOURCE (not $0) so the repo root is found when the script is sourced too.
_melvor_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

# Subshell: `set -e` and friends stay inside it instead of leaking into an interactive shell.
(
  set -euo pipefail
  root="$_melvor_root"
  (cd "$root/ui" && npm ci --ignore-scripts && npm run build)
  dotnet publish "$root/src/Melvor.App" -c Release -o "$root/publish"
  ls -la "$root/publish"
)
_melvor_status=$?
unset _melvor_root
# `return` when sourced, `exit` when executed.
return "$_melvor_status" 2>/dev/null || exit "$_melvor_status"
