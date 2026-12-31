#!/usr/bin/env bash
# run.sh <engine> <repetition> <results> <part>...: runs parts of the suites that need PostgreSQL on an engine, each on a
# server of its own, and writes `<results>/<engine>__<part>__<repetition>` for summary.py. The parts are the shards of
# ci.yml. A failure of a test does not stop it, and a test that hangs is cut by the limit of the part: what is wanted is
# the count, which summary.py takes from the output when the run was cut and wrote no results.
set -uo pipefail

engine=${1:?engine}
repetition=${2:?repetition}
results=${3:?results}
shift 3
limit=${LIMIT:-18m}
here=$(cd "$(dirname "$0")" && pwd)

case $engine in
  container) export GOODB_TEST_POSTGRES= ;;
  memory) export GOODB_TEST_POSTGRES=memory ;;
esac

suites_of() { # <part>: a line for each suite, its project and its filter
  case $1 in
    provider) echo 'Goodb.Provider.PostgreSql.Tests /*/*/*/*' ;;
    chosen) echo 'Goodb.Providers.ConformanceTests /*/*/(GroupBy*)|(PolicyC*)|(Upsert*)|(Transaction*)|(SharedPart*)/*' ;;
    conformance-1) echo 'Goodb.Providers.ConformanceTests /*/*/(A*)|(B*)|(D*)|(I*)/*' ;;
    conformance-2) echo 'Goodb.Providers.ConformanceTests /*/*/(C*)&(!Comm*)/*' ;;
    conformance-3) echo 'Goodb.Providers.ConformanceTests /*/*/(Comm*)|(E*)|(L*)|(M*)|(R*)/*' ;;
    conformance-4) echo 'Goodb.Providers.ConformanceTests /*/*/(F*)|(G*)|(H*)|(J*)|(K*)|(N*)|(O*)|(P*)|(Q*)|(S*)|(T*)|(U*)|(V*)|(W*)|(X*)|(Y*)|(Z*)/*' ;;
    migrations-1) echo 'Goodb.Migrations.FunctionalTests /*/*/(A*)|(B*)|(C*)|(D*)|(E*)|(F*)|(G*)|(H*)|(I*)|(J*)|(K*)|(L*)|(M*)|(P*)|(W*)/*' ;;
    migrations-2) echo 'Goodb.Migrations.FunctionalTests /*/*/(N*)|(O*)|(Q*)|(R*)|(S*)|(T*)|(U*)|(V*)|(X*)|(Y*)|(Z*)/*' ;;
    *) echo "no part '$1'" >&2; return 1 ;;
  esac
}

# The hundredths of a second that the cores of the machine worked, waited for the disk, and had in all.
cores() { awk '/^cpu /{print $2+$3+$4+$7+$8+$9, $6, $2+$3+$4+$5+$6+$7+$8+$9}' /proc/stat; }

outside=
start() { # <folder>
  case $engine in
    container | memory) ;;
    *)
      "$here/start.sh" "$engine" "$1" || return 1
      outside=$1
      GOODB_TEST_POSTGRES=$(cat "$1/connection")
      export GOODB_TEST_POSTGRES
      ;;
  esac
}
stop() {
  if [[ $outside ]]; then
    kill -INT "$(cat "$outside/pid")" 2> /dev/null
    for _ in $(seq 1 50); do kill -0 "$(cat "$outside/pid")" 2> /dev/null || break; sleep 0.1; done
    kill -KILL "$(cat "$outside/pid")" 2> /dev/null
    outside=
  fi
}
trap stop EXIT

work=$(mktemp -d)
first=1

for part in "$@"; do
  read -r project filter < <(suites_of "$part") || exit 1
  out="$results/${engine}__${part}__${repetition}"
  mkdir -p "$out"

  # The server alone, once for each job.
  if [[ $first ]]; then
    first=
    start "$work/measure" || exit 1
    timeout 180 dotnet run --no-build "$here/measure.cs" 2> "$out/measure.err" | grep -P '\t' > "$out/measure.tsv"
    if [[ $outside ]]; then
      sed -i '/^start of the server, ms/d' "$out/measure.tsv"
      printf 'start of the server, ms\t%s\n' "$(cat "$outside/start-ms")" >> "$out/measure.tsv"
      [[ -f $outside/initdb-ms ]] && printf 'initdb, ms\t%s\n' "$(cat "$outside/initdb-ms")" >> "$out/measure.tsv"
    fi
    stop
    cat "$out/measure.tsv"
  fi

  program="./tests/$project/bin/Release/net11.0/$project"
  start "$work/$part" || exit 1

  read -r busy0 disk0 all0 < <(cores)
  from=$(date +%s%N)
  /usr/bin/time -f '%U %S' -o "$work/cpu" timeout -k 10 -s INT "$limit" "$program" \
    --no-progress --disable-logo --no-ansi --output Detailed --treenode-filter "$filter" \
    --report-trx --report-trx-filename "$part.trx" --results-directory "$out" > "$out/output.txt" 2>&1
  code=$?
  to=$(date +%s%N)
  read -r busy1 disk1 all1 < <(cores)

  own=$(tail -1 "$work/cpu" | awk '{print $1+$2}')
  {
    printf 'exit\t%s\n' "$code"
    awk -v b=$((busy1 - busy0)) -v d=$((disk1 - disk0)) -v a=$((all1 - all0)) -v n=$((to - from)) -v own="$own" 'BEGIN {
      printf "suites\t%.1f\nbusy\t%.1f\ndisk\t%.1f\nown\t%.1f\nother\t%.1f\n", n/1e9, 100*b/a, 100*d/a, own, b/100-own }'
    printf 'processor\t%s\n' "$(sed -n 's/^model name.*: //p' /proc/cpuinfo | head -1)"
  } > "$out/job.tsv"
  echo "== $engine $part"
  cat "$out/job.tsv"
  grep -aE '^  (total|failed|succeeded|skipped|duration):' "$out/output.txt"

  if [[ $outside ]]; then tail -c 200000 "$outside/log" > "$out/server.log"; fi
  gzip -f "$out/output.txt"
  stop
done
