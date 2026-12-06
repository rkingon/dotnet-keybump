#!/usr/bin/env bash
# Puts a `keybump` on PATH for the rest of the job, outside the checkout, so every step (and every historical tree) is
# read by the same one: exactly the KeyBump the action's version ref names (v1.2.3, trusted to be the release's tag),
# or a build (KEYBUMP_DLL), copied out of the checkout first. At any other ref it fails rather than guess.
set -euo pipefail

# SemVer 2.0 without build metadata, as KeyBump's own versions are.
number='(0|[1-9][0-9]*)'
identifier='(0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)'
semver="$number\\.$number\\.$number(-$identifier(\\.$identifier)*)?"

bin="$RUNNER_TEMP/keybump-bin"
mkdir -p "$bin"

if [ -n "${KEYBUMP_DLL:-}" ]; then
  test -f "$KEYBUMP_DLL" || { echo "::error::No KeyBump at $KEYBUMP_DLL."; exit 1; }
  build="$RUNNER_TEMP/keybump-build"
  rm -rf "$build"
  cp -R "$(dirname "$KEYBUMP_DLL")" "$build"
  dll="$build/$(basename "$KEYBUMP_DLL")"
elif [[ "${ACTION_REF:-}" =~ ^v($semver)$ ]]; then
  version="${BASH_REMATCH[1]}"
  # A directory of this run's own: one found lying around isn't proof of what's in it.
  mkdir -p "$RUNNER_TEMP/keybump-tool"
  dir=$(mktemp -d "$RUNNER_TEMP/keybump-tool/$version.XXXXXX")
  dotnet tool install KeyBump --version "$version" --tool-path "$dir"
  dll=$(find "$dir/.store" -name keybump.dll -path '*/tools/*' | head -n 1)
  test -f "$dll" || { echo "::error::KeyBump $version installed no keybump.dll."; exit 1; }
else
  echo "::error::Use the KeyBump actions at a release tag (@v1.2.3), not '${ACTION_REF:-}': the tag is the KeyBump they install."
  exit 1
fi

# Through dotnet, not the tool's launcher, which needs DOTNET_ROOT to find the runtime.
printf '#!/usr/bin/env bash\nexec dotnet %q "$@"\n' "$dll" > "$bin/keybump"
chmod +x "$bin/keybump"
echo "$bin" >> "$GITHUB_PATH"
