#!/usr/bin/env bash
# timed.sh <name> <folder> <command>...: runs a command and writes how long it took, the processor it used, and how busy
# the cores of the machine were in each second of it: `<folder>/<name>.tsv` and `<name>.cores`.
set -uo pipefail
name=${1:?name}; folder=${2:?folder}; shift 2
mkdir -p "$folder"

( while :; do awk '/^cpu /{print $2+$3+$4+$7+$8+$9, $2+$3+$4+$5+$6+$7+$8+$9}' /proc/stat; sleep 1; done ) > "$folder/$name.cores" &
sampler=$!
/usr/bin/time -f '%e %U %S %M' -o "$folder/$name.time" "$@" > "$folder/$name.txt" 2>&1
code=$?
kill $sampler

awk -v name="$name" -v code=$code -v cores="$(nproc)" '
  FNR == 1 && NR != 1 { second = 1 }
  !second { if (NR > 1 && $2 > all) { share = ($1 - busy) / ($2 - all); n++; sum += share; if (share > .9) full++; if (share < .5) half++ } busy = $1; all = $2; next }
  { last = $0 }
  END { split(last, t, " "); if (!n) n = 1
    printf "| %s | %.0f | %.0f | %.1f of %d | %.0f%% | %.0f%% | %.0f%% | %.0f | %d |\n", name, t[1], t[2] + t[3], (t[2] + t[3]) / t[1], cores, 100 * sum / n, 100 * full / n, 100 * half / n, t[4] / 1024, code }
' "$folder/$name.cores" "$folder/$name.time" | tee "$folder/$name.tsv"
exit $code
