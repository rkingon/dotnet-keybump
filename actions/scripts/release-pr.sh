#!/usr/bin/env bash
# Rebuilds the release branch from the base's current tip (so a replayed or queued event can't rebuild an older draft),
# keeping the opening paragraph a person wrote, and pushes only over the branch it read from: an edit made meanwhile
# loses the lease, and the rebuild starts again. Then opens the pull request, or brings it up to date.
set -euo pipefail

: "${BRANCH:?}" "${BASE:?}"
if [ "$BRANCH" = "$BASE" ]; then
  echo "::error::The release branch can't be $BASE itself: the release is pushed there before anyone reviews it."
  exit 1
fi

git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"

for attempt in 1 2 3; do
  git fetch -q origin "+refs/heads/$BASE:refs/keybump/base"
  git checkout -q --force --detach refs/keybump/base
  git clean -qfd

  plan=$(keybump plan)
  if ! grep -qx 'pending=true' <<< "$plan"; then
    echo "Nothing waits in .keybump/ on $BASE: no release to draft."
    exit 0
  fi

  status=0
  git ls-remote --exit-code origin "refs/heads/$BRANCH" > /dev/null || status=$?
  if [ "$status" -eq 0 ]; then
    git fetch -q origin "+refs/heads/$BRANCH:refs/keybump/previous"
    lease="refs/heads/$BRANCH:$(git rev-parse refs/keybump/previous)"
    summary=(--summary-from refs/keybump/previous)
  elif [ "$status" -eq 2 ]; then
    lease="refs/heads/$BRANCH:"
    summary=(--draft)
  else
    exit "$status"
  fi

  keybump release "${summary[@]}"
  version=$(keybump latest)
  git add -A
  git commit -q -m "Release $version"
  if git push -q --force-with-lease="$lease" origin "HEAD:refs/heads/$BRANCH"; then
    break
  fi
  if [ "$attempt" -eq 3 ]; then
    echo "::error::The release branch kept moving while it was rebuilt."
    exit 1
  fi
  echo "The release branch moved while it was rebuilt; again ($attempt of 3)."
done

notes=$(keybump notes "$version" --link-base "$GITHUB_SERVER_URL/$GITHUB_REPOSITORY/blob/$(git rev-parse HEAD)/")
# shellcheck disable=SC2016 # the backticks are markdown
body=$(printf 'Write what the release is in the changelog, where it says `TODO(keybump)`, then merge: publishing tags `v%s`. A push to %s rebuilds this pull request and keeps what you wrote.\n\n---\n\n%s' "$version" "$BASE" "$notes")
number=$(gh pr list --head "$BRANCH" --state open --json number --jq '.[0].number // empty')
if [ -n "$number" ]; then
  gh pr edit "$number" --base "$BASE" --title "Release $version" --body "$body"
else
  gh pr create --base "$BASE" --head "$BRANCH" --title "Release $version" --body "$body"
fi
