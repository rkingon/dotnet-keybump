#!/usr/bin/env bash
# Puts a `keybump` on PATH for the rest of the job, outside the checkout, so every step (and every historical tree) is
# read by the same one. KEYBUMP_DLL runs a build, copied out of the checkout first; otherwise the version is exactly the
# action's release tag (v1.2.3), else the exact version the repository's own tool manifest pins, and anything else
# fails rather than guess.
set -euo pipefail

semver='(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?'
bin="$RUNNER_TEMP/keybump-bin"
mkdir -p "$bin"

if [ -n "${KEYBUMP_DLL:-}" ]; then
  test -f "$KEYBUMP_DLL" || { echo "::error::No KeyBump at $KEYBUMP_DLL."; exit 1; }
  build="$RUNNER_TEMP/keybump-build"
  rm -rf "$build"
  cp -R "$(dirname "$KEYBUMP_DLL")" "$build"
  dll="$build/$(basename "$KEYBUMP_DLL")"
else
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
    # The manifest contract KeyBump's own reader holds: a tools object, a KeyBump object, one exact version.
    version=$(jq -er '
      if (.tools | type) != "object" then error("no tools object") else . end
      | [.tools | to_entries[] | select(.key | ascii_downcase == "keybump") | .value]
      | if length != 1 or (.[0] | type) != "object" or (.[0].version | type) != "string" then error("no KeyBump pin") else .[0].version end
    ' "$manifest") || { echo "::error::$manifest pins no KeyBump: dotnet tool install --local KeyBump."; exit 1; }
    if [[ ! "$version" =~ ^$semver$ ]]; then
      echo "::error::$manifest pins KeyBump to '$version', which isn't one exact version."
      exit 1
    fi
  fi

  dir="$RUNNER_TEMP/keybump-tool/$version"
  if [ ! -d "$dir/.store" ]; then
    dotnet tool install KeyBump --version "$version" --tool-path "$dir"
  fi
  dll=$(find "$dir/.store" -name keybump.dll -path '*/tools/*' | head -n 1)
  test -f "$dll" || { echo "::error::KeyBump $version installed no keybump.dll."; exit 1; }
fi

# Through dotnet, not the tool's launcher, which needs DOTNET_ROOT to find the runtime.
printf '#!/usr/bin/env bash\nexec dotnet %q "$@"\n' "$dll" > "$bin/keybump"
chmod +x "$bin/keybump"
echo "$bin" >> "$GITHUB_PATH"
