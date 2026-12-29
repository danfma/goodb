#!/usr/bin/env bash
# Tests of GitVersion.yml and release-version.sh, run against a throw-away git repository. They need the .NET SDK and
# the tools of dotnet-tools.json (dotnet tool restore). The repository takes the SDK of global.json, as this one does.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"

# The throw-away repository has no remote; GitVersion's build-server mode (detected from GITHUB_ACTIONS) requires
# exactly one. These tests cover the configuration, so run it in local mode.
unset GITHUB_ACTIONS
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failures=0

check() {
  local description="$1" expected="$2" actual="$3"

  if [ "$actual" = "$expected" ]; then
    echo "ok   $description -> $actual"
  else
    echo "FAIL $description -> expected [$expected], got [$actual]"
    failures=$((failures + 1))
  fi
}

release() {
  "$here/release-version.sh" "$1" 2> /dev/null | tr '\n' ' ' | sed 's/ $//' || echo "FAIL"
}

commit() { git commit -q --allow-empty -m "$1"; }

# Each bump case starts from the same stable tag.
bump_from_stable() {
  local message="$1" expected="$2"

  git reset -q --hard v0.1.0
  commit "$message"
  check "after v0.1.0: $(printf '%s' "$message" | tr '\n' ' ')" "version=$expected resume=false" "$(release alpha)"
}

cp "$root/GitVersion.yml" "$root/dotnet-tools.json" "$root/global.json" "$work/"
cd "$work"
git init -q -b main
git config user.email test@example.com
git config user.name test
git config commit.gpgsign false
git config tag.gpgsign false
git add .
git commit -q -m "chore: init"
# A history that had breaks and features before the first tag.
commit "feat!: before the first release"

check "first release" "version=0.1.0-alpha.1 resume=false" "$(release alpha)"
git tag v0.1.0-alpha.1
check "HEAD already tagged" "version=0.1.0-alpha.1 resume=true" "$(release alpha)"
check "another channel on a tagged commit" "version=0.1.0-beta.1 resume=false" "$(release beta)"
commit "feat: a"
check "next alpha counts releases" "version=0.1.0-alpha.2 resume=false" "$(release alpha)"
check "beta channel" "version=0.1.0-beta.1 resume=false" "$(release beta)"
git tag v0.1.0-beta.1
commit "fix: b"
check "alpha after beta is rejected" "FAIL" "$(release alpha)"
check "rc after beta" "version=0.1.0-rc.1 resume=false" "$(release rc)"
check "stable promotion" "version=0.1.0 resume=false" "$(release stable)"
git tag v0.1.0
check "stable on the same commit again" "version=0.1.0 resume=true" "$(release stable)"
check "unknown channel" "FAIL" "$(release gamma)"

bump_from_stable "chore: c" 0.1.1-alpha.1
bump_from_stable "fix: c" 0.1.1-alpha.1
bump_from_stable "feat: c" 0.2.0-alpha.1
bump_from_stable "fix!: c" 0.2.0-alpha.1
bump_from_stable "refactor(083)!: c" 0.2.0-alpha.1
bump_from_stable "feat(039): c" 0.2.0-alpha.1
bump_from_stable $'fix: c\n\nBREAKING CHANGE: d' 0.2.0-alpha.1
bump_from_stable $'feat: c\n\n+semver: major' 1.0.0-alpha.1

# A tag that already exists on another commit must block the release.
git reset -q --hard v0.1.0
commit "fix: e"
git tag v0.1.1-alpha.1
git reset -q --hard v0.1.0
commit "fix: f"
check "tag exists on another commit" "FAIL" "$(release alpha)"

# A tag with a label outside the channel list must block instead of being ranked arbitrarily.
git tag -d v0.1.1-alpha.1 > /dev/null
git tag v0.1.1-preview.1 v0.1.0
check "unknown label on an existing tag" "FAIL" "$(release alpha)"

if [ "$failures" -gt 0 ]; then
  echo "$failures versioning test(s) failed"
  exit 1
fi

echo "All versioning tests passed"
