#!/usr/bin/env bash
# Runs a command up to <attempts> times, killing any attempt that runs longer than <seconds> (with its child processes), and waits
# 15 s, 30 s, 45 s ... between attempts (issue #839). For the downloads and installs of CI jobs: tool archives, browser builds,
# system packages. A test or a build must never run under it: a real failure would only be repeated.
#
#   .github/scripts/retry.sh <attempts> <seconds> <command> [arguments...]
#   .github/scripts/download.sh is the checksummed download built on it.
set -uo pipefail

if [ $# -lt 3 ]; then
  echo "usage: $0 <attempts> <seconds> <command> [arguments...]" >&2
  exit 2
fi
attempts=$1
seconds=$2
shift 2

# GNU timeout: `timeout` on Linux and in Git Bash on Windows, Homebrew coreutils' `gtimeout` on macOS. Without either, attempts are
# not time-limited (the step's timeout-minutes still is).
limit=()
if command -v gtimeout >/dev/null 2>&1; then
  limit=(gtimeout --kill-after=10 "${seconds}")
elif timeout --version >/dev/null 2>&1; then
  limit=(timeout --kill-after=10 "${seconds}")
fi

status=1
for attempt in $(seq 1 "${attempts}"); do
  # --kill-after: a command that ignores TERM (a stalled package manager) is killed 10 s later.
  ${limit[@]+"${limit[@]}"} "$@"
  status=$?
  if [ "${status}" -eq 0 ]; then
    exit 0
  fi
  if [ "${attempt}" -lt "${attempts}" ]; then
    reason="failed with exit code ${status}"
    [ "${status}" -eq 124 ] && reason="timed out after ${seconds} s"
    echo "::warning title=Retrying::attempt ${attempt} of ${attempts} of '$*' ${reason}"
    sleep $((attempt * 15))
  fi
done

echo "::error title=Retries exhausted::'$*' failed ${attempts} times (last exit code ${status})"
exit "${status}"
