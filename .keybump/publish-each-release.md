---
bump: patch
---

## Upgrading
- **Publishing workflows should publish from `keybump unpublished --json`,** each release from its own commit, not the
  commit that started the run: a failed or replaced run used to ship later code under the release's version. The
  README's workflow shows the shape.

## KeyBump
- **`keybump unpublished [--json]`:** each release after the newest one tagged `v<version>`, oldest first, with the
  first commit on main where it was complete. Merges, squashes and rebases resolve alike, archived releases keep their
  place, and a renamed changelog is followed. It fails rather than guess: a shallow clone, a release merged as a
  draft, or one whose own commit can't be told.
- **`keybump latest --commit`:** the newest release's commit, the same way.
