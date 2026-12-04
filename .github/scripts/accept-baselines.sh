#!/usr/bin/env bash
# Whether a pull request's run accepts its CI-recorded figures (issue #839; .github/workflows/README.md, "Accepting CI-recorded
# figures"): the allocation baseline (bench/baselines/gate/allocations.json) and the Native AOT size probes
# (bench/baselines/gate/sizes.json). It does when the pull request carries the `accept-baselines` label AND either its head branch is
# an integration/* branch, or the repository's owner applied the label (the most recent `labeled` event for it). A label anyone
# else applied, including an implementer agent, is ignored and the gates compare exactly as always.
#
# Reads EVENT, HEAD_REF, PR, GITHUB_REPOSITORY and OWNER (the repository owner's login) from the environment; writes accept and
# reason to GITHUB_OUTPUT (default stdout). For tests (.github/scripts/test-accept-baselines.sh), ACCEPT_LABELS (newline-separated)
# and ACCEPT_LABELER (the login of the label's last applier, empty for none) replace the API calls.
set -euo pipefail

output="${GITHUB_OUTPUT:-/dev/stdout}"
label=accept-baselines
accept=false
reason="not a pull request"

if [ "${EVENT}" = pull_request ]; then
  if [ -n "${ACCEPT_LABELS+set}" ]; then
    labels="${ACCEPT_LABELS}"
  else
    labels=$(gh pr view "${PR}" --repo "${GITHUB_REPOSITORY}" --json labels --jq '.labels[].name')
  fi
  if ! grep -qx "${label}" <<< "${labels}"; then
    reason="the pull request is not labeled ${label}"
  elif [[ "${HEAD_REF}" == integration/* ]]; then
    accept=true
    reason="labeled ${label} on the integration branch ${HEAD_REF}"
  else
    if [ -n "${ACCEPT_LABELER+set}" ]; then
      labeler="${ACCEPT_LABELER}"
    else
      labeler=$(gh api --paginate "repos/${GITHUB_REPOSITORY}/issues/${PR}/events" \
        --jq ".[] | select(.event == \"labeled\" and .label.name == \"${label}\") | .actor.login" | tail -n 1)
    fi
    if [ -n "${labeler}" ] && [ "${labeler}" = "${OWNER}" ]; then
      accept=true
      reason="labeled ${label} by the repository owner"
    else
      reason="labeled ${label} by '${labeler:-unknown}', not the repository owner, on a branch that is not integration/*: ignored"
    fi
  fi
fi

{
  echo "accept=${accept}"
  echo "reason=${reason}"
} >> "${output}"
