#!/usr/bin/env bash
# Proves that a release folder holds Goodb.LanguageServer and every platform package named in
# ToolPackageRuntimeIdentifiers, installs the tool from that folder alone, and proves that it answers.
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

rids_line=$(sed -n 's|.*<ToolPackageRuntimeIdentifiers>\(.*\)</ToolPackageRuntimeIdentifiers>.*|\1|p' "$csproj")
[[ -n $rids_line ]] || fail "ToolPackageRuntimeIdentifiers not found in $csproj"

IFS=';' read -r -a rids <<<"$rids_line"

packages=(Goodb.LanguageServer)
for rid in "${rids[@]}"; do
  [[ -n $rid ]] || continue
  packages+=("Goodb.LanguageServer.$rid")
done

for package in "${packages[@]}"; do
  file="$feed/$package.$version.nupkg"
  [[ -f $file ]] || fail "$package.$version.nupkg is missing from $feed"
  unzip -p "$file" "$package.nuspec" | grep -q '<license type="expression">MIT</license>' ||
    fail "$package does not declare its licence"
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
