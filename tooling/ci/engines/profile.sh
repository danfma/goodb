#!/usr/bin/env bash
# profile.sh <folder>: with the results of the language suites in the folder, runs their ten slowest classes again, each
# alone, and writes in markdown what each costs by itself and the methods where its threads were most often found.
set -uo pipefail
folder=${1:?folder}
here=$(cd "$(dirname "$0")" && pwd)

dotnet tool install dotnet-trace --version 11.0.756701 --tool-path "$folder/tools" > /dev/null || exit 1

echo
echo "### The ten slowest classes, each alone"
echo
echo "| Class | Seconds | CPU s | Cores it used | Cores busy | Seconds over 90% | Seconds under 50% | Memory, MB | Exit |"
echo "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |"

names=()
for project in Goodb.Language.Tests Goodb.SourceGeneration.Tests; do
  while read -r class; do names+=("$project $class"); done < <(python3 -B "$here/classes.py" --names 5 "$folder/$project.trx")
done

for name in "${names[@]}"; do
  read -r project class <<< "$name"
  "$here/timed.sh" "$class" "$folder/alone" "./tests/$project/bin/Release/net11.0/$project" \
    --no-progress --disable-logo --no-ansi --treenode-filter "/*/*/$class/*"
done

for name in "${names[@]}"; do
  read -r project class <<< "$name"
  trace="$folder/$class.nettrace"
  timeout 180 "$folder/tools/dotnet-trace" collect --profile dotnet-sampled-thread-time --duration 00:00:01:00 \
    --output "$trace" -- "./tests/$project/bin/Release/net11.0/$project" \
    --no-progress --disable-logo --no-ansi --treenode-filter "/*/*/$class/*" > "$folder/$class.trace.txt" 2>&1
  for kind in '' --inclusive; do
    printf '\n<details><summary>%s, %s</summary>\n\n```\n' "$class" "${kind:-by itself}"
    timeout 120 "$folder/tools/dotnet-trace" report "$trace" topN -n 25 $kind 2>&1 | cut -c1-200
    printf '```\n\n</details>\n'
  done
  rm -f "$trace"
done
