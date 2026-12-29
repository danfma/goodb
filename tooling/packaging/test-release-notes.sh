#!/usr/bin/env bash
# Tests of release-notes.sh and cliff.toml, run against a throw-away git repository. They need git-cliff on the PATH
# (tooling/packaging/install-git-cliff.sh) and no network.
# shellcheck disable=SC2016 # backticks and $() in single quotes are the text under test
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"

if ! command -v git-cliff > /dev/null; then
  echo "git-cliff is not on the PATH; run tooling/packaging/install-git-cliff.sh <directory>" >&2
  exit 1
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failures=0

export GITHUB_REPOSITORY="acme/widget"
export RELEASE_NOTES_WARNINGS="$work/warnings"
mkdir -p "$work/repo"

pass() { echo "ok   $1"; }

fail() {
  echo "FAIL $1"
  failures=$((failures + 1))
}

has() {
  if grep -qF -- "$2" "$work/notes"; then pass "$1"; else fail "$1 -> missing [$2]"; fi
}

lacks() {
  if grep -qF -- "$2" "$work/notes"; then fail "$1 -> unexpected [$2]"; else pass "$1"; fi
}

line() {
  if grep -qxF -- "$2" "$work/notes"; then pass "$1"; else fail "$1 -> no line [$2]"; fi
}

warns() {
  if grep -qF -- "$2" "$RELEASE_NOTES_WARNINGS"; then pass "$1"; else fail "$1 -> no warning [$2]"; fi
}

notes() {
  : > "$RELEASE_NOTES_WARNINGS"

  if ! "$here/release-notes.sh" "$@" > "$work/notes" 2> "$work/errors"; then
    fail "release-notes.sh $* exited non-zero: $(cat "$work/errors")"
  fi
}

# The script exits non-zero and says why.
stops() {
  local description="$1" message="$2"
  shift 2

  if ! "$here/release-notes.sh" "$@" > /dev/null 2> "$work/errors" && grep -qF -- "$message" "$work/errors"; then
    pass "$description"
  else
    fail "$description"
  fi
}

commit() { git commit -q --allow-empty -m "$1"; }

cd "$work/repo"
git init -q -b main
git config user.email test@example.com
git config user.name test
git config commit.gpgsign false
git config tag.gpgsign false
commit "chore: init"
commit "feat: old work"

# --- the first release ------------------------------------------------------------------------
notes 0.1.0-alpha.1
has "the first release says that it is alpha" "This is alpha software"
line "it links the guide at the commit" \
  "- [Getting started](https://github.com/acme/widget/blob/$(git rev-parse HEAD)/docs/getting-started.md)"
has "it links the releases of the tooling" "/tooling/RELEASES.md)"
lacks "it lists no commit" "old work"
git tag v0.1.0-alpha.1
notes 0.1.0-alpha.1
has "resumed first release ignores its own tag" "This is alpha software"

# --- grouping ---------------------------------------------------------------------------------
commit "docs: explain sessions"
commit "perf(flush): allocate less"
commit "fix(sql): quote aliases"
commit "feat(083): matched by"

for subject in "docs(spec): propose" "build: pin" "ci: cache" "chore: tidy" "test: cover" "refactor: split" \
  "style: format" "[Spec Kit] progress"; do
  commit "$subject"
done

notes 0.1.0-alpha.2
headings="$(grep '^## ' "$work/notes" | tr '\n' '|')"

if [ "$headings" = "## ✨ Features|## 🐛 Fixes|## ⚡ Performance|## 📚 Documentation|" ]; then
  pass "group order"
else
  fail "group order -> $headings"
fi

line "a scoped entry" "- **083:** Matched by"
lacks "omitted types" "Propose"
lacks "what is before the last tag" "Old work"
line "omitted count" "_8 other changes are not listed._"
line "compare link" "**Full changelog:** https://github.com/acme/widget/compare/v0.1.0-alpha.1...v0.1.0-alpha.2"
git tag v0.1.0-alpha.2

# --- breaking changes, and what GitHub would read as something else ---------------------------
commit "refactor(api)!: rename the interface"
commit 'feat!: Reference<T> for @octocat and `Query<T>()`'
commit 'fix: stray ` before <details> for @hubot'
commit 'fix: bind `id = @id` in SQL'
commit 'fix: keep @when_deleted'
commit "chore: footer only

BREAKING CHANGE: the footer counts"
commit "revert: drop the footer"
commit 'Revert "feat: old work"'

notes 0.2.0-alpha.1

if [ "$(grep -m1 '^## ' "$work/notes")" = "## ⚠️ Breaking changes" ]; then
  pass "breaking is the first group"
else
  fail "breaking is the first group"
fi

has "a break points to the releases of the tooling" "What to change is in [tooling/RELEASES.md]("
line "a breaking refactor is listed" "- **api:** Rename the interface"
has "a BREAKING CHANGE footer marks the commit as breaking" "Footer only"
has "a title is escaped and mentions nobody, except in code" 'Reference&lt;T> for `@octocat` and `Query<T>()`'
has "a stray backtick hides nothing in a title" 'Stray  before &lt;details> for `@hubot`'
has "a mention inside code in a title is left alone" 'Bind `id = @id` in SQL'
has "an annotation with an underscore is quoted whole" 'Keep `@when_deleted`'
warns "a revert in the range" "drop the footer"
warns "a revert as GitHub writes it" "old work"
git tag v0.2.0-alpha.1

# --- ranges -----------------------------------------------------------------------------------
commit "feat: second alpha work"
notes 0.2.0-alpha.2
has "pre-release lists the work since the last tag" "Second alpha work"
lacks "pre-release stops at the last tag" "Rename the interface"
git tag v0.2.0-alpha.2
notes 0.2.0-alpha.2
has "resumed pre-release ignores its own tag" "Second alpha work"

notes 0.2.0
has "the first stable lists what came since the first release" "Explain sessions"
has "it includes the last alpha" "Second alpha work"
lacks "it stops at the first release" "Old work"
line "it compares with the first release" \
  "**Full changelog:** https://github.com/acme/widget/compare/v0.1.0-alpha.1...v0.2.0"

# Pre-release tags do not split a stable release.
if [ "$(grep -c '^## ✨ Features' "$work/notes")" = 1 ]; then
  pass "a stable release has each group once"
else
  fail "a stable release has each group once"
fi

git tag v0.2.0
commit "fix: after stable"
git tag v0.2.1-alpha.1
commit "fix: more"
notes 0.2.1
has "stable starts at the last stable tag" "After stable"
lacks "stable does not repeat the previous stable" "Second alpha work"
line "stable compare link" "**Full changelog:** https://github.com/acme/widget/compare/v0.2.0...v0.2.1"

# --- published range --------------------------------------------------------------------------
notes v0.2.0-alpha.1 v0.2.0-alpha.2 0.2.0-alpha.2
has "published range" "Second alpha work"
lacks "published range ends at the ref" "After stable"
stops "a published range has a start" "usage:" "" v0.2.0-alpha.2 0.2.0-alpha.2

mkdir sub
cd sub
notes v0.2.0-alpha.1 v0.2.0-alpha.2 0.2.0-alpha.2
has "run from a subdirectory" "Second alpha work"
cd ..

# --- nothing to show --------------------------------------------------------------------------
git tag v0.2.1
commit "ci: faster"
notes 0.2.2-alpha.1
line "no user-visible change" "No user-visible changes."
line "one omitted change" "_1 other change is not listed._"

# --- size -------------------------------------------------------------------------------------
long="$(head -c 61000 /dev/zero | tr '\0' 'b')"
commit "feat: $long"
commit "feat: $long"
stops "notes that cannot fit stop the script" "too long for a GitHub release" 0.3.0-alpha.1

if [ "$failures" -gt 0 ]; then
  echo "$failures release notes test(s) failed"
  exit 1
fi

echo "All release notes tests passed"
