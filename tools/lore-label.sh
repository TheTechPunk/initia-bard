#!/usr/bin/env bash
# Lore's release label (Director, 2026-12-04): lore-2.1 is "v2.1"; every push to main after it is v2.2a, v2.2b, ...
# (then v2.2aa, v2.2ab, ... after z). The Nth first-parent commit on main after lore-2.1 is the Nth label, so a
# re-run gives the same label. Usage: lore-label.sh [commit]  (default HEAD). Needs full history and the tag.
set -euo pipefail
rev="${1:-HEAD}"
if ! git rev-parse -q --verify "refs/tags/lore-2.1" >/dev/null; then echo "dev"; exit 0; fi
if git merge-base --is-ancestor "$rev" lore-2.1 2>/dev/null; then echo "v2.1"; exit 0; fi
n=$(git rev-list --first-parent --count "lore-2.1..$rev")
s=""
while [ "$n" -gt 0 ]; do n=$((n - 1)); s="$(printf "\\$(printf '%03o' $((97 + n % 26)))")$s"; n=$((n / 26)); done
echo "v2.2$s"
