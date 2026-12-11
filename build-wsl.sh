#!/usr/bin/env bash
set -euo pipefail

project_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
windows_script="$(wslpath -w "$project_dir/build.ps1")"

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$windows_script"
chmod +x -- "$project_dir/dist/SundayStack.exe"

if [[ "${1:-}" == "--run" ]]; then
    "$project_dir/dist/SundayStack.exe"
fi
