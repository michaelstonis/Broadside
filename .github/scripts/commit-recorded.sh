#!/usr/bin/env bash
# Commits a figure file a run re-recorded to the pull request's branch (issue #839; .github/workflows/README.md, "Accepting
# CI-recorded figures"). Runs in a job that checked out the branch (not the merge commit) with a token that can push, and only when
# .github/scripts/accept-baselines.sh accepted the run. Does nothing when the file did not change. Another accepting job may push
# to the same branch at the same time (the allocation baseline and the size probes), so a rejected push is rebased and retried.
#
#   .github/scripts/commit-recorded.sh <branch> <file> <commit subject>
set -euo pipefail

if [ $# -ne 3 ]; then
  echo "usage: $0 <branch> <file> <commit subject>" >&2
  exit 2
fi
branch=$1
file=$2
subject=$3

git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
git add -- "${file}"
if git diff --cached --quiet; then
  echo "${file} is unchanged; nothing to commit."
  exit 0
fi
git commit -q -m "${subject}" -m "Recorded by ${GITHUB_SERVER_URL:-}/${GITHUB_REPOSITORY:-}/actions/runs/${GITHUB_RUN_ID:-} under the accept-baselines label."
for attempt in 1 2 3; do
  if git push origin "HEAD:${branch}"; then
    echo "Committed ${file} to ${branch}."
    exit 0
  fi
  echo "::warning title=accept-baselines::push attempt ${attempt} was rejected; rebasing on ${branch}"
  git pull -q --rebase origin "${branch}"
done
echo "::error title=accept-baselines::could not push ${file} to ${branch}"
exit 1
