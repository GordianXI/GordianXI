#!/usr/bin/env bash
# Starts a packaged GordianXI once and checks that it comes up as the right version and stays up (#1404):
#   check-start.sh <executable> <data folder> <version>
# <data folder> is where this copy keeps its data (GordianStorage): beside the executable, or the per-user folder for a
# macOS bundle. Needs a display; on a Linux runner, run it under xvfb-run.
set -euo pipefail

exe=$1
logs=$2/logs/system
version=$3

"$exe" &
pid=$!
trap 'kill "$pid" 2>/dev/null || true' EXIT

started=
for _ in $(seq 60); do
  if grep -rqsF "GordianXI $version" "$logs"; then started=1; break; fi
  kill -0 "$pid" 2>/dev/null || break
  sleep 1
done
# Long enough for the main window, its fonts and its native libraries to load.
if [ -n "$started" ]; then sleep 15; fi
alive=
kill -0 "$pid" 2>/dev/null && alive=1

echo "--- $logs"
cat "$logs"/* 2>/dev/null || true
echo "---"
if [ -z "$started" ]; then echo "::error::The packaged app never logged \"GordianXI $version\"."; exit 1; fi
if [ -z "$alive" ]; then echo "::error::The packaged app logged its start and then exited."; exit 1; fi
if grep -rqE '\[(FATAL|Fatal)\]|Unhandled exception;' "$logs"; then echo "::error::The packaged app logged a crash."; exit 1; fi
echo "Started as $version and still running."
