#!/usr/bin/env bash
# Installs the sample's APK on the connected emulator or device, starts the smoke run (the intent extra "smoke") and waits for its
# verdict in logcat: BROADSIDE_SMOKE_OK passes; BROADSIDE_SMOKE_FAILED, a native abort, or the process dying first fails (#368).
# It first waits until the emulator has finished booting (sys.boot_completed and a package manager that answers): started on a
# device that has just come back from "adb: device offline", the app was stopped by the system a few seconds in, with no crash and
# no verdict (issue #839). An app that exits silently like that is started once more; one that crashes or fails never is.
# Usage: smoke-android.sh <path to .apk> [timeout in seconds, default 300]
set -euo pipefail

apk=${1:?usage: smoke-android.sh <path to .apk> [timeout in seconds]}
timeout=${2:-300}
package=dev.broadside.viewer.sample

# Whether the app's process runs: 0 it runs, 1 it is gone, 2 adb could not tell (the device went offline for a moment; adb exits
# 255 then). A failed adb is never taken for an app that exited.
app_state() {
  local out rc
  out=$(adb shell pidof "$package" 2>/dev/null) && rc=0 || rc=$?
  out=${out//$'\r'/}
  if (( rc == 0 )) && [[ -n "$out" ]]; then return 0; fi
  if (( rc == 0 || rc == 1 )); then return 1; fi # older adb exits 0 with no output when pidof finds nothing
  adb wait-for-device || true
  return 2
}

dump_log() {
  echo "--- logcat (runtime, crash and smoke lines) ---"
  adb logcat -d | grep -E "BROADSIDE_SMOKE|monodroid|DOTNET|AndroidRuntime|libc|DEBUG|$package" | tail -n 200 || true
}

# Waits until the device has booted and its package manager answers, up to 5 minutes.
wait_ready() {
  adb wait-for-device
  for _ in $(seq 1 150); do
    if [[ "$(adb shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" == 1 ]] && adb shell pm path android >/dev/null 2>&1; then
      return 0
    fi
    sleep 2
  done
  echo "The device did not finish booting within 5 minutes."
  return 1
}

# One smoke run: 0 passed, 1 failed, 3 the app exited without a verdict or a crash (worth one more start).
run() {
  adb logcat -c
  start=$SECONDS
  adb shell am start -W -n "$package/.MainActivity" --ez smoke true
  # pidof fails when the process is already gone; let the loop below report that with the log instead of set -e aborting here.
  pid=$(adb shell pidof "$package" | tr -d '\r' || true)

  while (( SECONDS - start < timeout )); do
    # adb can fail for a moment (exit 255) while the device is busy; poll again rather than let set -e end the run.
    log=$(adb logcat -d || true)
    if grep -q "BROADSIDE_SMOKE_OK" <<<"$log"; then
      grep -m 1 "BROADSIDE_SMOKE_OK" <<<"$log"
      echo "Smoke run passed in $(( SECONDS - start )) s."
      return 0
    fi

    # monodroid only logs for .NET apps, and this emulator runs one; a fatal signal counts only in the app's process.
    if grep -qE "BROADSIDE_SMOKE_FAILED|F monodroid" <<<"$log" || { [[ -n "$pid" ]] && grep -qE "Fatal signal.* pid $pid " <<<"$log"; }; then
      echo "Smoke run failed after $(( SECONDS - start )) s."
      dump_log
      return 1
    fi

    set +e; app_state; state=$?; set -e
    if (( state == 1 )); then
      echo "The app exited after $(( SECONDS - start )) s without a smoke verdict."
      dump_log
      return 3
    fi

    sleep 2
  done

  echo "No smoke verdict within $timeout s."
  dump_log
  return 1
}

wait_ready
adb install -r "$apk"
set +e; run; result=$?; set -e
if (( result == 3 )); then
  echo "::warning title=MAUI smoke::The app exited without a verdict or a crash; starting it once more."
  adb shell am force-stop "$package" || true
  wait_ready
  set +e; run; result=$?; set -e
fi
(( result == 0 )) || exit 1
