#!/usr/bin/env bash
# Writes the release notes of a version to stdout. The first release says what Goodb is; each one after it lists the
# commit subjects since the one before (cliff.toml). A break is explained in tooling/RELEASES.md, which the notes link.
# Usage: release-notes.sh <version>                            a release of HEAD; v<version> may
#                                                              or may not exist yet
#        release-notes.sh <from-tag> <to-ref> <version>        a published range
# Needs git-cliff (tooling/packaging/install-git-cliff.sh) after the first release. Warnings go to stderr and, when
# RELEASE_NOTES_WARNINGS names a file, to that file as a Markdown list.
set -euo pipefail

usage="usage: release-notes.sh <version> | <from-tag> <to-ref> <version>"
here="$(cd "$(dirname "$0")" && pwd)"

fail() {
  echo "::error::$1" >&2
  exit 1
}

warn() {
  echo "::warning::$1" >&2

  if [ -n "${RELEASE_NOTES_WARNINGS:-}" ]; then
    echo "- $1" >> "$RELEASE_NOTES_WARNINGS"
  fi
}

case $# in
  1) version="$1" to=HEAD from="" ;;
  3) from="$1" to="$2" version="$3" ;;
  *) fail "$usage" ;;
esac

[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]] || fail "'$version' is not a version"
to_sha="$(git rev-parse --verify --quiet "$to^{commit}")" || fail "unknown ref '$to'"

# The previous release: for a pre-release, the last v* tag reachable; for a stable release, the last stable one, or the
# first release when there is no stable one. The tag of this version is already on HEAD in a resumed run, so it is
# skipped.
if [ $# -eq 1 ]; then
  exclude=(--exclude "v$version")

  if [[ "$version" != *-* ]]; then
    exclude+=(--exclude '*-*')
  fi

  from="$(git describe --tags --abbrev=0 --match 'v[0-9]*' "${exclude[@]}" "$to_sha" 2> /dev/null || true)"

  if [ -z "$from" ]; then
    from="$(git tag --merged "$to_sha" --sort=version:refname --list 'v[0-9]*' | awk -v own="v$version" '$0 != own && !found { print; found = 1 }')"
  fi
elif [ -z "$from" ]; then
  fail "$usage"
fi

repository="${GITHUB_REPOSITORY:-}"

if [ -z "$repository" ]; then
  repository="$(git remote get-url origin | sed -E 's#\.git$##; s#^.*github\.com[:/]##')"
fi

url="https://github.com/$repository"

# Nothing to compare with: the whole history is not a list that somebody reads. The links are of the commit, which the
# tag does not exist yet to name when the notes are approved.
if [ -z "$from" ]; then
  cat <<NOTES
Goodb is an AOT-first ORM for .NET 10 and later: schema, queries and mutations are written in GoodbQL, and a source
generator turns them into C# types and SQL that is fixed at build time.

This is alpha software: every version may break the one before it.

- [Getting started]($url/blob/$to_sha/docs/getting-started.md)
- [What changed, and what to change]($url/blob/$to_sha/tooling/RELEASES.md)
NOTES
  exit 0
fi

git rev-parse --verify --quiet "$from^{commit}" > /dev/null || fail "unknown tag '$from'"

# git-cliff lists only the commits that touch the current directory.
cd "$(git rev-parse --show-toplevel)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# No tag splits the range: a stable release spans several pre-release tags.
git-cliff --config "$here/cliff.toml" --offline --tag-pattern '^$' "$from..$to_sha" > "$work/grouped"

# Escapes "<" and puts "@name" in backticks outside code spans, in a commit subject. An unpaired
# backtick opens no span: they are all removed.
# shellcheck disable=SC2016 # the backticks in the sed program are literal
escape() {
  printf '%s\n' "$1" \
    | awk 'BEGIN { FS = OFS = "`" } NF && NF % 2 == 0 { gsub(/`/, "") }
        { for (i = 1; i <= NF; i += 2) gsub(/</, "\\&lt;", $i) } 1' \
    | sed -E -e ':a' -e 's/^((([^`]|`[^`]*`)*[^A-Za-z0-9`])?)(@[A-Za-z0-9][A-Za-z0-9_\/-]*)/\1`\4`/' -e 'ta'
}

render() {
  local line escaped listed=0 total=0 omitted

  while IFS= read -r line || [ -n "$line" ]; do
    case "$line" in
      "## "*)
        printf '\n%s\n\n' "$line"
        ;;
      "@breaking")
        printf 'What to change is in [tooling/RELEASES.md](%s/blob/%s/tooling/RELEASES.md).\n\n' "$url" "$to_sha"
        ;;
      "- "*)
        listed=$((listed + 1))
        escaped="$(escape "${line#- }")"
        echo "- $escaped"
        ;;
      "@total "*)
        total="${line//[^0-9]/}"
        ;;
      ?*) fail "unexpected line from cliff.toml: $line" ;;
    esac
  done < "$work/grouped"

  if [ "$listed" -eq 0 ]; then
    printf '\nNo user-visible changes.\n'
  fi

  omitted=$((total - listed))

  if [ "$omitted" -eq 1 ]; then
    printf '\n_1 other change is not listed._\n'
  elif [ "$omitted" -gt 1 ]; then
    printf '\n_%s other changes are not listed._\n' "$omitted"
  fi

  printf '\n**Full changelog:** %s/compare/%s...v%s\n' "$url" "$from" "$version"
}

# A revert is only counted, so what it undid may still be listed.
while IFS= read -r subject; do
  escaped="$(escape "$subject")"
  warn "The range has a revert, check that the notes do not announce what it undid: $escaped"
done < <(git log --format=%s "$from..$to_sha" | grep -E '^([Rr]evert[(!: ])' || true)

render > "$work/notes"

# A release body holds 125,000 characters; longer notes would only fail after the nuget.org push.
[ "$(wc -c < "$work/notes")" -le 120000 ] || fail "the notes are too long for a GitHub release"

# The first line of the notes is not blank.
sed '1{/^$/d;}' "$work/notes"
