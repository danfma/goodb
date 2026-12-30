#!/usr/bin/env bash
# Packs one platform package of Goodb.LanguageServer (or its 'any' fallback), checks for warnings and MIT licence,
# and proves that the packaged executable answers via tooling/language-server/smoke.sh.
#
# Usage: pack-language-server.sh <rid> <version> <output folder>
set -euo pipefail

[[ $# -eq 3 ]] || {
  echo "usage: pack-language-server.sh <rid> <version> <output folder>" >&2
  exit 2
}

rid=$1
version=$2
mkdir -p "$3"
out=$(cd "$3" && pwd -P)
repository=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)

work=$(cd "$(mktemp -d "${TMPDIR:-/tmp}/goodb-ls-pack.XXXXXX")" && pwd -P)
cleanup() { rm -rf "$work"; }
trap cleanup EXIT

fail() {
  echo "FAILED: $*" >&2
  exit 1
}

python_bin() {
  local candidate
  for candidate in python python3; do
    if command -v "$candidate" >/dev/null 2>&1 &&
      "$candidate" -c 'import sys; sys.exit(0 if sys.version_info[0] >= 3 else 1)' >/dev/null 2>&1; then
      echo "$candidate"
      return 0
    fi
  done
  return 1
}

dotnet pack "$repository/src/Goodb.LanguageServer/Goodb.LanguageServer.csproj" \
  -c Release -r "$rid" -o "$out" -p:Version="$version" | tee "$work/pack.log"

if grep -E 'warning [A-Z]+[0-9]+' "$work/pack.log"; then
  fail "packing Goodb.LanguageServer.$rid produced warnings"
fi

package="$out/Goodb.LanguageServer.$rid.$version.nupkg"
[[ -f $package ]] || fail "missing $package"

extracted="$work/extracted"
mkdir -p "$extracted"

if command -v unzip >/dev/null 2>&1; then
  unzip -q "$package" -d "$extracted"
else
  py=$(python_bin) || fail "neither unzip nor Python 3 is available"
  pkg_path=$package
  ext_path=$extracted
  if command -v cygpath >/dev/null 2>&1; then
    pkg_path=$(cygpath -w "$package")
    ext_path=$(cygpath -w "$extracted")
  fi
  "$py" -m zipfile -e "$pkg_path" "$ext_path"
fi

grep -q '<license type="expression">MIT</license>' "$extracted/Goodb.LanguageServer.$rid.nuspec" ||
  fail "Goodb.LanguageServer.$rid does not declare its licence"
bash "$repository/tooling/packaging/check-icon.sh" "$extracted" || fail "Goodb.LanguageServer.$rid has no icon"

case "$rid" in
  any)
    dll=$(find "$extracted/tools" -path "*/any/goodb-language-server.dll" | head -n 1)
    [[ -n $dll ]] || fail "goodb-language-server.dll not found in $package"
    bash "$repository/tooling/language-server/smoke.sh" dotnet "$dll"
    ;;
  win-*)
    exe="$extracted/tools/any/$rid/goodb-language-server.exe"
    [[ -f $exe ]] || fail "goodb-language-server.exe not found in $package"
    bash "$repository/tooling/language-server/smoke.sh" "$exe"
    ;;
  *)
    exe="$extracted/tools/any/$rid/goodb-language-server"
    [[ -f $exe ]] || fail "goodb-language-server not found in $package"
    chmod +x "$exe"
    bash "$repository/tooling/language-server/smoke.sh" "$exe"
    ;;
esac
