#!/usr/bin/env bash
# Publishes each release from the commit that made it, oldest first: checks it, packs it with the caller's command,
# pushes it, then tags it and creates its GitHub release. What's unpublished is read afresh, never taken from an
# earlier plan, so a rerun picks up exactly where the last one stopped. The first failure stops the rest.
set -euo pipefail

: "${PACK:?}" "${SOURCE:?}" "${LINK_BASE:?}"

list=$(keybump unpublished)
if [ -z "$list" ]; then
  echo "Every release is published."
  exit 0
fi

while read -r version commit <&3; do
  echo "::group::$version from $commit"
  git checkout -q --force "$commit"
  git clean -qxdf
  keybump check

  notes="$RUNNER_TEMP/keybump-notes.md"
  keybump notes "$version" --link-base "$LINK_BASE" > "$notes"
  test -s "$notes"

  out="$RUNNER_TEMP/keybump-packages/$version"
  rm -rf "$out"
  mkdir -p "$out"
  VERSION="$version" OUT="$out" bash -euo pipefail -c "$PACK"
  shopt -s nullglob
  packages=("$out"/*.nupkg)
  shopt -u nullglob
  if [ "${#packages[@]}" -eq 0 ]; then
    echo "::error::pack left no .nupkg in \$OUT for $version."
    exit 1
  fi

  dotnet nuget push "$out/*.nupkg" --api-key "${NUGET_API_KEY:-}" --source "$SOURCE" --skip-duplicate
  # A tag says it's published, so it comes last.
  gh release create "v$version" --target "$commit" --title "v$version" --notes-file "$notes"
  echo "::endgroup::"
done 3<<< "$list"
