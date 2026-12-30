#!/usr/bin/env bash
# Runs the Goodb comparative benchmark suite (Goodb vs Dapper.AOT, EF Core and NHibernate) on a Linux machine with
# Docker and the .NET 10 SDK, and stores the reports under docs/benchmarks/results/<version>/.
#
# Usage:
#   tooling/benchmarks/run-all.sh <version>
#   tooling/benchmarks/run-all.sh --trial <version>-trial
#   tooling/benchmarks/run-all.sh --ci --rounds 3 --job default <version>
#   tooling/benchmarks/run-all.sh round <N> <version>
#   tooling/benchmarks/run-all.sh again <N> <suite> <filter> <version>
#
# The results record the machine, package versions, commit, and load average, run the equality check before any
# measurement, and stop immediately if any library returns different data or leaves different rows behind.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
image="postgres:17-alpine"
port="${BENCH_PORT:-55432}"
relay_port="${BENCH_RELAY_PORT:-56432}"
delay_ms=1
sqlite="$root/tests/Goodb.Benchmarks"
postgresql="$root/tests/Goodb.Benchmarks.PostgreSql"
first_call="$root/tests/Goodb.Benchmarks.FirstCall"
suite="$postgresql/bin/Release/net10.0/Goodb.Benchmarks.PostgreSql.dll"

trial=0
ci=0
rounds=""
job=""
output=""
positional=()

while [ $# -gt 0 ]; do
  case "$1" in
    --trial)
      trial=1
      shift
      ;;
    --ci)
      ci=1
      shift
      ;;
    --rounds)
      rounds="${2:?--rounds requires a value}"
      shift 2
      ;;
    --job)
      job="${2:?--job requires a value}"
      shift 2
      ;;
    --output)
      output="${2:?--output requires a value}"
      shift 2
      ;;
    -h | --help)
      sed -n '2,12p' "$0"
      exit 0
      ;;
    -*)
      echo "Unknown option: $1" >&2
      exit 1
      ;;
    *)
      positional+=("$1")
      shift
      ;;
  esac
done

mode="all"
version=""
round_num=""
again_suite=""
again_filter=""

case "${positional[0]:-}" in
  round)
    [ "${#positional[@]}" -eq 3 ] || { echo "usage: $0 round N VERSION" >&2; exit 1; }
    mode="round"
    round_num="${positional[1]}"
    version="${positional[2]}"
    ;;
  again)
    [ "${#positional[@]}" -eq 5 ] || { echo "usage: $0 again N SUITE FILTER VERSION" >&2; exit 1; }
    mode="again"
    round_num="${positional[1]}"
    again_suite="${positional[2]}"
    again_filter="${positional[3]}"
    version="${positional[4]}"
    ;;
  "")
    echo "usage: $0 [--trial] [--ci] [--rounds N] [--job default|short|dry] <version>" >&2
    exit 1
    ;;
  *)
    [ "${#positional[@]}" -eq 1 ] || { echo "Unexpected arguments: ${positional[*]}" >&2; exit 1; }
    version="${positional[0]}"
    ;;
esac

if ! [[ "$version" =~ ^[A-Za-z0-9][A-Za-z0-9._-]*$ ]]; then
  echo "Invalid version name: $version" >&2
  exit 1
fi

if [ -n "$round_num" ] && ! [[ "$round_num" =~ ^[1-9][0-9]*$ ]]; then
  echo "Round number must be a positive integer: $round_num" >&2
  exit 1
fi

if [ -z "$rounds" ]; then
  rounds=$([ "$trial" -eq 1 ] && echo 1 || echo 3)
fi

if ! [[ "$rounds" =~ ^[1-9][0-9]*$ ]]; then
  echo "Rounds must be a positive integer: $rounds" >&2
  exit 1
fi

if [ -z "$job" ]; then
  job=$([ "$trial" -eq 1 ] && echo short || echo default)
fi

job_args=()
case "$job" in
  default) ;;
  short) job_args=(--job short) ;;
  dry) job_args=(--job dry) ;;
  *)
    echo "Unknown job preset: $job (expected default, short, or dry)" >&2
    exit 1
    ;;
esac

processes=$([ "$trial" -eq 1 ] && echo 5 || echo 25)
results="${output:-$root/docs/benchmarks/results/$version}"
server="goodb-bench-server-$$"
work="${TMPDIR:-/tmp}/goodb-bench-$$"
direct="Host=127.0.0.1;Port=$port;Username=postgres;Password=bench;Database=postgres"
delayed="Host=127.0.0.1;Port=$relay_port;Username=postgres;Password=bench;Database=postgres"
relay_pid=""

cleanup() {
  [ -z "$relay_pid" ] || kill "$relay_pid" 2>/dev/null || true
  docker rm -f "$server" >/dev/null 2>&1 || true
  rm -rf "$work"
}

package_version() {
  local name="$1"
  if [ "$name" = "Npgsql" ]; then
    sed -n 's/.*<NpgsqlVersion[^>]*>\([^<]*\)<\/NpgsqlVersion>.*/\1/p' "$root/Directory.Packages.props" | head -n 1
  else
    sed -n "s/.*<PackageVersion Include=\"${name}\" Version=\"\([^\"]*\)\".*/\1/p" "$root/Directory.Packages.props" | head -n 1
  fi
}

log_load() {
  echo "$(date -u +%FT%TZ) $1: $(uptime | sed 's/.*load average/load average/')" | tee -a "$results/uptime.txt"
}

wait_quiet() {
  if [ "$trial" -eq 0 ] && [ "$ci" -eq 0 ]; then
    while awk '{ exit !($1 > 0.6) }' /proc/loadavg; do sleep 15; done
  fi
  log_load "$1"
}

prepare() {
  if [ "$trial" -eq 0 ] && [ -n "$(git -C "$root" status --porcelain -- src tests tooling/benchmarks Directory.Packages.props)" ]; then
    echo "Commit the sources first: the results name their commit." >&2
    exit 1
  fi

  if [ "$trial" -eq 0 ] && [ "$ci" -eq 0 ] && [ -n "$(docker ps -q)" ]; then
    echo "Stop the other containers first." >&2
    exit 1
  fi

  mkdir -p "$results" "$work"
  dotnet build -c Release "$sqlite" >/dev/null
  dotnet build -c Release "$postgresql" >/dev/null

  for library in Goodb DapperAot EfCore NHibernate; do
    dotnet build -c Release "$first_call/$library" >/dev/null
  done

  # Native AOT for the libraries that are made for it, each in its own folder.
  local rid
  rid="$(dotnet --info | awk '/ RID:/ { print $2 }')"
  rm -rf "$work/aot" "$work/aot-dapper"
  dotnet publish -c Release "$first_call/Goodb" -r "$rid" -p:NativeAot=true -o "$work/aot" >/dev/null
  dotnet publish -c Release "$first_call/DapperAot" -r "$rid" -p:NativeAot=true -o "$work/aot-dapper" >/dev/null

  commit="$(git -C "$root" log -1 --format=%H -- src tests tooling/benchmarks Directory.Packages.props)"

  if [ "$trial" -eq 0 ] && [ -f "$results/environment.txt" ] && ! grep -q "commit: $commit" "$results/environment.txt"; then
    echo "$results holds results of another commit: move them away first." >&2
    exit 1
  fi

  {
    echo "version: $version"
    echo "commit: $commit"
    echo "date: $(date -u +%F)"
    [ "$trial" -eq 1 ] && echo "trial: true"
    [ "$ci" -eq 1 ] && echo "runner: github-actions"
    echo "job: $job"
    echo "rounds: $rounds"
    echo "architecture: $(uname -m)"
    echo "cores: $(nproc)"
    echo "memory: $(awk '/MemTotal/ { printf "%.1f GiB", $2 / 1048576 }' /proc/meminfo)"
    echo "operating system: $(. /etc/os-release && echo "${NAME:-Linux}${VERSION_ID:+ $VERSION_ID}" | sed 's/Docker Hardened Images (\(.*\))/\1/'), Linux $(uname -r)"
    echo "dotnet sdk: $(dotnet --version)"
    echo "native aot binary bytes (Goodb): $(stat -c %s "$work/aot/FirstCall.Goodb")"
    echo "native aot binary bytes (Dapper.AOT): $(stat -c %s "$work/aot-dapper/FirstCall.DapperAot")"
    for pkg in Dapper.AOT Dapper Microsoft.EntityFrameworkCore.Sqlite Npgsql.EntityFrameworkCore.PostgreSQL NHibernate Npgsql BenchmarkDotNet; do
      echo "package ${pkg}: $(package_version "$pkg")"
    done
  } >"$results/environment.txt"

  cat "$results/environment.txt"

  trap cleanup EXIT
  docker run -d --rm --name "$server" --network host -e POSTGRES_PASSWORD=bench "$image" -p "$port" >/dev/null

  local attempts=0
  until docker exec "$server" pg_isready -q -h 127.0.0.1 -p "$port" -U postgres 2>/dev/null; do
    if ! docker inspect -f '{{.State.Running}}' "$server" 2>/dev/null | grep -qx true; then
      echo "PostgreSQL container '$server' stopped before becoming ready." >&2
      docker logs "$server" >&2 || true
      exit 1
    fi
    attempts=$((attempts + 1))
    if [ "$attempts" -ge 120 ]; then
      echo "Timed out waiting for PostgreSQL container '$server' on port $port." >&2
      docker logs "$server" >&2 || true
      exit 1
    fi
    sleep 0.5
  done

  docker exec "$server" psql -p "$port" -U postgres -Atc 'SELECT version()' >"$results/postgresql-version.txt"
  cat "$results/postgresql-version.txt"

  # Verify equality before starting any measurement; stop immediately if any library disagrees.
  echo "Checking equal results on SQLite..."
  dotnet run -c Release --no-build --project "$sqlite" -- check
  echo "Checking equal results on PostgreSQL..."
  GOODB_BENCH_POSTGRES="$direct" dotnet run -c Release --no-build --project "$postgresql" -- check
}

start_relay() {
  dotnet "$suite" relay "$relay_port" "127.0.0.1:$port" "$delay_ms" >"$work/relay.log" 2>&1 &
  relay_pid=$!
  local attempts=0
  until grep -q Relay "$work/relay.log" 2>/dev/null; do
    if ! kill -0 "$relay_pid" 2>/dev/null; then
      echo "Relay process exited before listening on port $relay_port:" >&2
      cat "$work/relay.log" >&2 || true
      exit 1
    fi
    attempts=$((attempts + 1))
    if [ "$attempts" -ge 100 ]; then
      echo "Timed out waiting for relay on port $relay_port:" >&2
      cat "$work/relay.log" >&2 || true
      exit 1
    fi
    sleep 0.2
  done
}

stop_relay() {
  kill "$relay_pid"
  wait "$relay_pid" 2>/dev/null || true
  relay_pid=""
}

# measure ROUND NAME PROJECT [BenchmarkDotNet arguments]
measure() {
  local round="$1" name="$2" project="$3"
  shift 3
  local artifacts="$work/artifacts/$round/$name"
  local into="$results/run-$round/$name"

  rm -rf "$artifacts"
  mkdir -p "$into"
  wait_quiet "run $round, $name"
  (cd "$root" && dotnet run -c Release --no-build --project "$project" -- "$@" --artifacts "$artifacts" "${job_args[@]}" ${BENCH_ARGS:-}) \
    >"$work/$name-$round.log" 2>&1 || { tail -40 "$work/$name-$round.log" >&2; return 1; }
  cp "$artifacts"/results/*-report-github.md "$artifacts"/results/*-report.csv "$into/"
}

suite_run() {
  local round="$1" name="$2" folder="$3"
  shift 3

  case "$name" in
    sqlite) measure "$round" "$folder" "$sqlite" --filter "$@" ;;
    postgresql) GOODB_BENCH_POSTGRES="$direct" measure "$round" "$folder" "$postgresql" --filter "$@" ;;
    postgresql-delay)
      start_relay
      GOODB_BENCH_POSTGRES="$delayed" measure "$round" "$folder" "$postgresql" --filter "$@"
      stop_relay
      ;;
    *) echo "Unknown suite $name" >&2; return 1 ;;
  esac
}

run_round() {
  local round="$1" into="$results/run-$1"
  mkdir -p "$into"

  suite_run "$round" sqlite sqlite '*'
  suite_run "$round" postgresql postgresql '*'

  start_relay
  {
    echo "direct: $(GOODB_BENCH_POSTGRES="$direct" dotnet "$suite" ping 2000)"
    echo "relay of $delay_ms ms: $(GOODB_BENCH_POSTGRES="$delayed" dotnet "$suite" ping 2000)"
  } >"$into/ping.txt"
  stop_relay
  suite_run "$round" postgresql-delay postgresql-delay '*'

  wait_quiet "run $round, first call"
  GOODB_BENCH_POSTGRES="$direct" dotnet "$suite" first-call "$into/first-call.csv" "$processes" \
    "Goodb=$first_call/Goodb/bin/Release/net10.0/FirstCall.Goodb" \
    "Dapper.AOT=$first_call/DapperAot/bin/Release/net10.0/FirstCall.DapperAot" \
    "EF Core=$first_call/EfCore/bin/Release/net10.0/FirstCall.EfCore" \
    "NHibernate=$first_call/NHibernate/bin/Release/net10.0/FirstCall.NHibernate" \
    "Goodb (Native AOT)=$work/aot/FirstCall.Goodb" \
    "Dapper.AOT (Native AOT)=$work/aot-dapper/FirstCall.DapperAot" >/dev/null
}

collect_statements() {
  GOODB_BENCH_POSTGRES="$direct" dotnet "$suite" statements "$results/statements.csv" >/dev/null
}

case "$mode" in
  all)
    prepare
    for i in $(seq 1 "$rounds"); do
      run_round "$i"
    done
    collect_statements
    ;;
  round)
    prepare
    run_round "$round_num"
    if [ ! -f "$results/statements.csv" ]; then
      collect_statements
    fi
    ;;
  again)
    prepare
    suite_run "$round_num" "$again_suite" "$again_suite-again" "$again_filter"
    ;;
esac
