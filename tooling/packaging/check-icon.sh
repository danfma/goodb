#!/usr/bin/env bash
# Proves that a package has the icon of Goodb: its nuspec names icon.png, and that file is the one of the repository,
# a PNG of 128 by 128.
#
# Usage: check-icon.sh <package.nupkg, or the folder that it was extracted into>
set -euo pipefail

[[ $# -eq 1 ]] || {
  echo "usage: check-icon.sh <package.nupkg | folder>" >&2
  exit 2
}

package=$1
icon=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)/docs/public/brand/icon.png

fail() {
  echo "$1: $2" >&2
  exit 1
}

# The width and the height are the two numbers of four bytes after the signature and the name of the first chunk.
size=$(od -An -tx1 -j16 -N8 "$icon" | tr -d ' \n')
[[ $size == 0000008000000080 ]] || fail "$icon" "is not of 128 by 128"

# entry <name pattern>: a file at the root of the package.
entry() {
  if [[ -d $package ]]; then
    # shellcheck disable=SC2086 # the pattern is expanded here
    cat "$package"/$1
  else
    unzip -p "$package" "$1"
  fi
}

# Read into a variable: under pipefail, `grep -q` that leaves early would fail the pipe.
nuspec=$(entry '*.nuspec')
grep -q '<icon>icon.png</icon>' <<<"$nuspec" || fail "$package" "names no icon"
entry icon.png | cmp -s - "$icon" || fail "$package" "does not hold the icon of the repository"
