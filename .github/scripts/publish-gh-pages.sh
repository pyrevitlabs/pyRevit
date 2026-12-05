#!/usr/bin/env bash
# Publish to (or remove from) the gh-pages branch without touching the rest of it.
#
#   publish-gh-pages.sh version <site-dir> <dev|X.Y>
#   publish-gh-pages.sh publish <site-dir> pr-preview/pr-<number>
#   publish-gh-pages.sh remove  pr-preview/pr-<number>
#
# "version" publishes the docs of a release (X.Y) or of develop (dev) into
# <version>/ and lets docs_versions.py update versions.json, latest/ and the
# root redirects. "publish" and "remove" manage pull request previews. No mode
# touches another version or another preview.
#
# With RELEASE=X.Y.Z, "version" records the release in <version>/.release and
# skips the deploy when that folder already holds a newer release, so a slow
# build of an older patch never replaces newer docs. Without RELEASE, the
# deploy replaces the docs and keeps the release already recorded. A skipped
# deploy still exits 0 and reports skipped=true and the published release in
# GITHUB_OUTPUT, for the workflow to decide whether the run fails.
#
# Environment:
#   PAGES_DIR       checkout of the gh-pages branch with push access (default: gh-pages)
#   COMMIT_MESSAGE  commit message (default: derived from the arguments)
#   RELEASE         X.Y.Z release being published by "version" (optional)
#
# The push is retried on top of a fresh fetch, so concurrent deploys of other
# previews do not make this one fail.
set -euo pipefail

BRANCH="gh-pages"
PREVIEW_ROOT="pr-preview"
PAGES_DIR="${PAGES_DIR:-gh-pages}"
SCRIPTS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PYTHON="${PYTHON:-python3}"
RELEASE="${RELEASE:-}"

mode="${1:-}"
case "$mode" in
  version) site="${2:?site directory required}"; target="${3:?version required}" ;;
  publish) site="${2:?site directory required}"; target="${3:?target required}" ;;
  remove)  site=""; target="${2:?target required}" ;;
  *) echo "usage: $0 version <site-dir> <dev|X.Y> | publish <site-dir> <target> | remove <target>" >&2; exit 2 ;;
esac

if [[ "$mode" == "version" ]]; then
  if [[ ! "$target" =~ ^(dev|[0-9]+\.[0-9]+)$ ]]; then
    echo "error: version must be 'dev' or 'X.Y', got '$target'" >&2
    exit 2
  fi
  if [[ -n "$RELEASE" && ! "$RELEASE" =~ ^${target//./\.}\.[0-9]+$ ]]; then
    echo "error: RELEASE must be '$target.<patch>', got '$RELEASE'" >&2
    exit 2
  fi
elif [[ ! "$target" =~ ^${PREVIEW_ROOT}/pr-[0-9]+$ ]]; then
  echo "error: target must be '${PREVIEW_ROOT}/pr-<number>', got '$target'" >&2
  exit 2
fi
if [[ "$mode" != "remove" ]]; then
  [[ -f "$site/index.html" ]] || { echo "error: $site/index.html not found" >&2; exit 1; }
  [[ ! -e "$site/$PREVIEW_ROOT" ]] || { echo "error: site must not contain $PREVIEW_ROOT/" >&2; exit 1; }
  site="$(cd "$site" && pwd)"
fi

newer_release_published() {
  [[ -n "$RELEASE" && -f "./$target/.release" ]] || return 1
  local published
  published="$(< "./$target/.release")"
  [[ "$published" != "$RELEASE" && "$(printf '%s
' "$published" "$RELEASE" | sort -V | tail -n 1)" == "$published" ]]
}

apply() {
  local release="$RELEASE"
  if [[ "$mode" == "version" && -z "$release" && -f "./$target/.release" ]]; then
    release="$(< "./$target/.release")"
  fi
  rm -rf "./$target"
  if [[ "$mode" != "remove" ]]; then
    mkdir -p "./$target"
    cp -a "$site/." "./$target/"
    rm -f "./$target/CNAME"
  fi
  if [[ "$mode" == "version" ]]; then
    [[ -z "$release" ]] || echo "$release" > "./$target/.release"
    [[ -f CNAME || ! -f "$site/CNAME" ]] || cp "$site/CNAME" CNAME
    "$PYTHON" "$SCRIPTS_DIR/docs_versions.py" . "$target"
  fi
  touch .nojekyll
}

changed="false"
skipped="false"
published=""
cd "$PAGES_DIR"
git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"

for attempt in 1 2 3 4 5; do
  git fetch --quiet --depth 1 origin "$BRANCH"
  git reset --quiet --hard FETCH_HEAD
  git clean --quiet -fdx
  if [[ "$mode" == "version" ]] && newer_release_published; then
    published="$(< "./$target/.release")"
    skipped="true"
    echo "/$target/ already holds $published, newer than $RELEASE. Skipping."
    break
  fi
  apply
  git add --all
  if git diff --cached --quiet; then
    echo "Nothing to change for '$target'."
    break
  fi
  git commit --quiet -m "${COMMIT_MESSAGE:-docs: $mode $target}"
  if git push --quiet origin "HEAD:$BRANCH"; then
    changed="true"
    echo "Pushed '$mode $target' to $BRANCH."
    break
  fi
  if [[ "$attempt" == 5 ]]; then
    echo "error: could not push to $BRANCH after $attempt attempts" >&2
    exit 1
  fi
  echo "Push rejected, retrying ($attempt/5)..."
  sleep $((attempt * 3))
done

if [[ -n "${GITHUB_OUTPUT:-}" ]]; then
  {
    echo "changed=$changed"
    echo "skipped=$skipped"
    echo "published=$published"
  } >> "$GITHUB_OUTPUT"
fi
