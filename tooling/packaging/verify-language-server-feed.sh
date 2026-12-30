#!/usr/bin/env bash
# Proves that a release folder holds Goodb.LanguageServer and exactly the platform packages named in
# ToolPackageRuntimeIdentifiers (and no unexpected symbols), installs the tool from that folder alone, and proves that
# it answers.
#
# Usage: verify-language-server-feed.sh <packages folder> <version>
set -euo pipefail

[[ $# -eq 2 ]] || {
  echo "usage: verify-language-server-feed.sh <packages folder> <version>" >&2
  exit 2
}

repository=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
feed=$(cd "$1" && pwd -P)
version=$2
csproj=$repository/src/Goodb.LanguageServer/Goodb.LanguageServer.csproj

fail() {
  echo "FAILED: $*" >&2
  exit 1
}

rids_line=$(dotnet msbuild "$csproj" -getProperty:ToolPackageRuntimeIdentifiers | tr -d '\r')
[[ -n $rids_line ]] || fail "ToolPackageRuntimeIdentifiers not found in $csproj"

IFS=';' read -r -a rids <<<"$rids_line"

packages=(Goodb.LanguageServer)
for rid in "${rids[@]}"; do
  [[ -n $rid ]] || continue
  packages+=("Goodb.LanguageServer.$rid")
done

diff <(printf "%s.$version.nupkg\n" "${packages[@]}" | sort) \
  <(cd "$feed" && ls ./Goodb.LanguageServer*.nupkg 2>/dev/null | sed 's|^\./||' | sort) ||
  fail "Goodb.LanguageServer packages in $feed do not match ToolPackageRuntimeIdentifiers"

if (cd "$feed" && ls ./Goodb.LanguageServer*.snupkg >/dev/null 2>&1); then
  fail "unexpected Goodb.LanguageServer symbols package in $feed"
fi

for package in "${packages[@]}"; do
  file="$feed/$package.$version.nupkg"
  unzip -p "$file" "$package.nuspec" | grep -q '<license type="expression">MIT</license>' ||
    fail "$package does not declare its licence"
  bash "$repository/tooling/packaging/check-icon.sh" "$file" || fail "$package has no icon"
done

work=$(cd "$(mktemp -d "${TMPDIR:-/tmp}/goodb-ls-feed.XXXXXX")" && pwd -P)
cleanup() { rm -rf "$work"; }
trap cleanup EXIT

cat >"$work/nuget.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="goodb" value="$feed" />
  </packageSources>
</configuration>
EOF

mkdir "$work/app"
(
  export NUGET_PACKAGES=$work/cache
  export DOTNET_CLI_HOME=$work/home
  cd "$work/app" &&
    dotnet new tool-manifest &&
    dotnet tool install Goodb.LanguageServer --version "$version" &&
    bash "$repository/tooling/language-server/smoke.sh" dotnet tool run goodb-language-server
) || fail "Goodb.LanguageServer failed when installed from $feed"

echo "All ${#packages[@]} Goodb.LanguageServer packages verified ($version)."
