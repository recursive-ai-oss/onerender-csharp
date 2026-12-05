#!/usr/bin/env bash
# Fetches the pinned web-platform-tests commit (tools/wpt/WPT_COMMIT) into
#   ${ONERENDER_CACHE:-$HOME/onerender/cache}/wpt/<commit>/
# Only the directories reftests need are unpacked (css/, shadow-dom/, fonts/, images/, common/, resources/, quirks/, media/);
# the checkout is a cache and is never committed. Safe to re-run: a finished fetch is kept.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
commit="$(tr -d '[:space:]' < "$here/WPT_COMMIT")"
cache="${ONERENDER_CACHE:-$HOME/onerender/cache}"
dest="$cache/wpt/$commit"
if [ -f "$dest/.complete-2" ]; then echo "$dest"; exit 0; fi
# GNU tar needs --wildcards to treat the member patterns as globs; bsdtar (macOS) always does and rejects the option.
wild=(); if tar --version 2>/dev/null | grep -q GNU; then wild=(--wildcards); fi
rm -rf "$dest.partial"; mkdir -p "$dest.partial"
# GNU tar needs --wildcards to match patterns; bsdtar (macOS) matches them without it and rejects the option.
wild=(--wildcards); tar --version 2>/dev/null | grep -qi bsdtar && wild=()
curl -fsSL --retry 3 "https://codeload.github.com/web-platform-tests/wpt/tar.gz/$commit" |
  tar -xz --strip-components=1 -C "$dest.partial" ${wild[@]+"${wild[@]}"} \
    '*/css/*' '*/shadow-dom/*' '*/fonts/*' '*/images/*' '*/common/*' '*/resources/*' '*/quirks/*' '*/media/*' '*/LICENSE.md'
rm -rf "$dest"; mv "$dest.partial" "$dest"
touch "$dest/.complete-2"
echo "$dest"
