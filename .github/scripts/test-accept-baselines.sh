#!/usr/bin/env bash
# Tests .github/scripts/accept-baselines.sh (issue #839): who may make a run accept its CI-recorded figures. Run from the repository
# root: .github/scripts/test-accept-baselines.sh. Exits 1 if any case fails.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
scratch=$(mktemp -d)
trap 'rm -rf "${scratch}"' EXIT
failures=0
cases=0

# check <name> <event> <head ref> <labels> <labeler> <expected accept>
check() {
  local name="$1" event="$2" head_ref="$3" labels="$4" labeler="$5" expected="$6" status=0 actual
  : > "${scratch}/output"
  (cd "${root}" && EVENT="${event}" HEAD_REF="${head_ref}" PR=1 GITHUB_REPOSITORY=x/y OWNER=owner ACCEPT_LABELS="${labels}" \
    ACCEPT_LABELER="${labeler}" GITHUB_OUTPUT="${scratch}/output" bash -e -o pipefail .github/scripts/accept-baselines.sh) || status=$?
  cases=$((cases + 1))
  actual=$(sed -n 's/^accept=//p' "${scratch}/output")
  if [ "${status}" -ne 0 ] || [ "${actual}" != "${expected}" ]; then
    echo "FAIL: ${name}: exit ${status}, accept '${actual}', expected '${expected}' ($(sed -n 's/^reason=//p' "${scratch}/output"))"
    failures=$((failures + 1))
  else
    echo "ok:   ${name}: accept ${actual}"
  fi
}

check "no label" pull_request 839-x "in-progress" owner false
check "owner labeled a feature branch" pull_request 839-x $'in-progress\naccept-baselines' owner true
check "someone else labeled a feature branch" pull_request 839-x "accept-baselines" agent-bot false
check "labeler unknown" pull_request 839-x "accept-baselines" "" false
check "integration branch, anyone labeled" pull_request integration/1.1.0-batch-13 "accept-baselines" agent-bot true
check "integration branch, no label" pull_request integration/1.1.0-batch-13 "" "" false
check "a branch merely named like an owner" pull_request owner "accept-baselines" agent-bot false
check "push" push main "accept-baselines" owner false
check "nightly" schedule "" "accept-baselines" owner false

echo "${cases} case(s), ${failures} failure(s)"
[ "${failures}" -eq 0 ]
