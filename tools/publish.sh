#!/usr/bin/env bash
# Builds the React UI and publishes the standalone Windows exe to ./publish/MelvorCalc.exe.
# Works from WSL/Linux (cross-publish) or Git Bash on Windows.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
(cd "$root/ui" && npm ci --ignore-scripts && npm run build)
dotnet publish "$root/src/Melvor.App" -c Release -o "$root/publish"
ls -la "$root/publish"
