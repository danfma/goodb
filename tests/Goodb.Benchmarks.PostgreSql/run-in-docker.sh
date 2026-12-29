#!/usr/bin/env bash
# Runs the suite with client and server on the same Docker network.
#
# On macOS and Windows, Docker Desktop's port forwarding adds several milliseconds to every response larger than
# about 8 KB. That delay is larger than anything the libraries do and it favours whoever answers in fewer bytes,
# so results taken through a published port are misleading. On Linux, `dotnet run` alone is fine.
#
# Usage: tests/Goodb.Benchmarks.PostgreSql/run-in-docker.sh [BenchmarkDotNet arguments, default: --filter '*']
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
name="goodb-bench-$$"

cleanup() {
  docker rm -f "$name-client" "$name-server" >/dev/null 2>&1 || true
  docker network rm "$name" >/dev/null 2>&1 || true
}
trap cleanup EXIT

if [ $# -eq 0 ]; then set -- --filter '*'; fi
mkdir -p "$root/BenchmarkDotNet.Artifacts/postgresql"

docker network create "$name" >/dev/null
docker run -d --rm --name "$name-server" --network "$name" -e POSTGRES_PASSWORD=bench postgres:17-alpine >/dev/null
until docker exec "$name-server" pg_isready -q -h 127.0.0.1 -U postgres; do sleep 0.5; done

# The sources travel as an archive: the container never touches this checkout's bin and obj folders, and the
# checkout may live on a volume that Docker does not share. Without global.json: the image says which SDK it is.
COPYFILE_DISABLE=1 tar -C "$root" -c --exclude=bin --exclude=obj \
  Directory.Build.props Directory.Packages.props nuget.config .editorconfig src tests |
  docker run -i --name "$name-client" --network "$name" -w /work \
    -e GOODB_BENCH_POSTGRES="Host=$name-server;Username=postgres;Password=bench" \
    mcr.microsoft.com/dotnet/sdk:10.0 bash -euo pipefail -c '
      tar -x --no-same-owner
      dotnet run -c Release --project tests/Goodb.Benchmarks.PostgreSql -- "$@" </dev/null
    ' _ "$@"

docker cp "$name-client:/work/BenchmarkDotNet.Artifacts/results/." "$root/BenchmarkDotNet.Artifacts/postgresql/"
echo "Reports: BenchmarkDotNet.Artifacts/postgresql/"
