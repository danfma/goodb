#!/usr/bin/env bash
# start.sh <pgmem|pgrust> <folder>: downloads an engine that is not PostgreSQL, checks it against the checksum written
# here, and starts it on a free port of this machine alone. It writes in the folder: `connection` (for
# GOODB_TEST_POSTGRES), `pid`, `start-ms` (from the start of the process to the first answer),
# `initdb-ms` where there is one, and `log`.
#
# They are programs of third parties. Each gets an empty environment, so no token and no name of a secret, and a folder
# of its own for its home. Licences: pgmem has the Functional Source License 1.1 (Apache 2.0 two years after each
# version), pgrust the AGPL 3.0. Nothing of them enters the repository or a package.
set -euo pipefail

engine=${1:?pgmem or pgrust}
folder=${2:?folder}
port=${PORT:-55432}

mkdir -p "$folder/home" "$folder/program"
folder=$(cd "$folder" && pwd)

fetch() { # <address> <sha256>
  curl --fail --silent --show-error --location --retry 3 --output "$folder/download.tar.gz" "$1"
  echo "$2  $folder/download.tar.gz" | sha256sum --check --quiet
  tar -xzf "$folder/download.tar.gz" -C "$folder/program" --no-same-owner
}

alone() { env -i PATH=/usr/bin:/bin HOME="$folder/home" LC_ALL=C.UTF-8 "$@"; }

# The same in place of the shell, so that the pid is that of the engine.
alone_exec() { exec env -i PATH=/usr/bin:/bin HOME="$folder/home" LC_ALL=C.UTF-8 "$@"; }

case $engine in
  pgmem)
    fetch https://github.com/tinkworks/pgmem/releases/download/v0.2.4/pgmem-v0.2.4-x86_64-unknown-linux-gnu.tar.gz \
      8bf129d199b6931c9fd4b60442e5a8ff6bdc85a2164d21976813471d2b0e4d77
    program=$(find "$folder/program" -name pgmem -type f | head -1)
    command=("$program" --host 127.0.0.1 --port "$port")
    login='Username=pgmem;Password=none;Database=pgmem'
    ;;
  pgrust)
    fetch https://pgrust.com/downloads/v0.4-beta/pgrust-0.4-beta-linux-x86_64.tar.gz \
      9a53fdc039ca338808702641369b0ac7d6c163124f76f2bfd21860b0be9fb7bb
    program=$(dirname "$(find "$folder/program" -path '*/bin/postgres' -type f | head -1)")
    # The locale of the database of the container is en_US.utf8, which there is that of musl: by code point, as here.
    prepared=$(date +%s%N)
    alone "$program/initdb" -D "$folder/data" --no-locale --encoding UTF8 -U postgres > "$folder/initdb.log" 2>&1
    echo $((($(date +%s%N) - prepared) / 1000000)) > "$folder/initdb-ms"
    ulimit -s 65520 || true
    # What its own page says to start it with, and the settings of the container of the tests.
    command=(env RUST_MIN_STACK=33554432 "$program/postgres" -D "$folder/data" -k "$folder" -p "$port"
      -c listen_addresses=127.0.0.1 -c io_method=sync -c max_stack_depth=60000
      -c fsync=off -c synchronous_commit=off -c full_page_writes=off
      -c max_connections=500 -c max_locks_per_transaction=256 ${PGRUST_OPTIONS:-})
    login='Username=postgres;Password=none;Database=postgres'
    ;;
  *) echo "pgmem or pgrust, not '$engine'" >&2; exit 2 ;;
esac

if (exec 3<> "/dev/tcp/127.0.0.1/$port") 2> /dev/null; then
  echo "something answers on port $port already: it would be measured in place of $engine" >&2
  exit 1
fi

started=$(date +%s%N)
(alone_exec "${command[@]}") > "$folder/log" 2>&1 < /dev/null &
echo $! > "$folder/pid"

# It is there once it takes a connection.
for _ in $(seq 1 3000); do
  kill -0 "$(cat "$folder/pid")" 2> /dev/null || break
  if (exec 3<> "/dev/tcp/127.0.0.1/$port") 2> /dev/null; then ready=1; break; fi
  sleep 0.01
done
[[ ${ready:-} ]] || { echo "$engine ended, or did not answer in 30 seconds" >&2; tail -50 "$folder/log" >&2; kill -KILL "$(cat "$folder/pid")" 2> /dev/null; exit 1; }
echo $((($(date +%s%N) - started) / 1000000)) > "$folder/start-ms"

# A command that never answers fails after 15 seconds instead of holding its test: the count has to come out.
echo "Host=127.0.0.1;Port=$port;$login;Timeout=15;Command Timeout=15;Cancellation Timeout=2000" > "$folder/connection"
echo "$engine answers on port $port after $(cat "$folder/start-ms") ms"
