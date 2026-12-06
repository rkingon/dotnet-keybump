#!/usr/bin/env bash
# Puts KeyBump outside the checkout, as $KEYBUMP, so every step (and every historical tree) is read by the same one.
# Its version is this action's own ref (v0.4.0 → 0.4.0), else the repository's tool manifest, else the newest.
set -euo pipefail

if [ -n "${KEYBUMP_COMMAND:-}" ]; then
  echo "KEYBUMP=$KEYBUMP_COMMAND" >> "$GITHUB_ENV"
  exit 0
fi

dir="$RUNNER_TEMP/keybump-tool"
if [ ! -d "$dir/.store" ]; then
  version=""
  if [[ "${ACTION_REF:-}" =~ ^v([0-9]+\.[0-9]+\.[0-9]+.*)$ ]]; then
    version="${BASH_REMATCH[1]}"
  else
    version=$(dotnet tool list --local 2> /dev/null | awk '$1 == "keybump" { print $2 }' || true)
  fi
  dotnet tool install KeyBump ${version:+--version "$version"} --tool-path "$dir"
fi
# Through dotnet, not the tool's launcher, which needs DOTNET_ROOT to find the runtime.
dll=$(find "$dir/.store" -name keybump.dll -path '*/tools/*' | head -n 1)
echo "KEYBUMP=dotnet $dll" >> "$GITHUB_ENV"
