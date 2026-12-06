#!/usr/bin/env bash
# Puts a `keybump` on PATH for the rest of the job, outside the checkout, so every step (and every historical tree) is
# read by the same one. KEYBUMP_DLL runs a build instead; otherwise the version is exactly the action's release tag
# (v1.2.3), else the repository's own tool manifest, and anything else fails rather than guess.
set -euo pipefail

bin="$RUNNER_TEMP/keybump-bin"
mkdir -p "$bin"

if [ -n "${KEYBUMP_DLL:-}" ]; then
  dll="$KEYBUMP_DLL"
else
  semver='(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?'
  if [[ "${ACTION_REF:-}" =~ ^v($semver)$ ]]; then
    version="${BASH_REMATCH[1]}"
  else
    manifest=""
    for candidate in .config/dotnet-tools.json dotnet-tools.json; do
      if [ -f "$candidate" ]; then manifest="$candidate"; break; fi
    done
    if [ -z "$manifest" ]; then
      echo "::error::Use the KeyBump actions at a release tag (@v1.2.3), or pin KeyBump in the repository's tool manifest."
      exit 1
    fi
    version=$(jq -er '.tools | to_entries[] | select(.key | ascii_downcase == "keybump") | .value.version' "$manifest") || {
      echo "::error::$manifest pins no KeyBump: dotnet tool install --local KeyBump."
      exit 1
    }
  fi

  dir="$RUNNER_TEMP/keybump-tool/$version"
  if [ ! -d "$dir/.store" ]; then
    dotnet tool install KeyBump --version "$version" --tool-path "$dir"
  fi
  dll=$(find "$dir/.store" -name keybump.dll -path '*/tools/*' | head -n 1)
fi

test -f "$dll" || { echo "::error::No KeyBump at $dll."; exit 1; }

# Through dotnet, not the tool's launcher, which needs DOTNET_ROOT to find the runtime.
printf '#!/usr/bin/env bash\nexec dotnet %q "$@"\n' "$dll" > "$bin/keybump"
chmod +x "$bin/keybump"
echo "$bin" >> "$GITHUB_PATH"
