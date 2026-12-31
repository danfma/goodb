#!/usr/bin/env bash
# schema-template.sh <results>: 278 conformance tests on each engine, twice, on databases copied from one that has the schema
# already, as #219 proposes, instead of a schema created for each test. What the copy needs in the tests is a patch
# (schema-template.patch), applied here and nowhere else.
set -uo pipefail
results=${1:?results}
here=$(cd "$(dirname "$0")" && pwd)

git apply "$here/schema-template.patch" || exit 1
dotnet build tests/Goodb.Providers.ConformanceTests/Goodb.Providers.ConformanceTests.csproj -c Release -v q || exit 1

export LIMIT=${LIMIT:-4m}
for turn in 1 2; do
  for engine in container pgmem pgrust; do
    # pgmem copies its own way, and takes no strategy.
    options='STRATEGY FILE_COPY'
    [[ $engine == pgmem ]] && options=
    GOODB_TRIAL_COPY=$options "$here/run.sh" "$engine" "$turn" "$results" chosen
  done
done
