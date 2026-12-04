#!/usr/bin/env bash
# Downloads a pinned tool archive and checks its SHA-256 (issue #839). curl retries transient errors itself (connection resets,
# 5xx, timeouts); a whole attempt that still fails, stalls past 5 minutes or yields a file with the wrong checksum (a truncated
# download) is started again, three times in all, through retry.sh.
#
#   .github/scripts/download.sh <url> <output file> <sha256>
set -euo pipefail

if [ $# -ne 3 ]; then
  echo "usage: $0 <url> <output file> <sha256>" >&2
  exit 2
fi
url=$1
out=$2
sha=$3
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

sum() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | cut -d ' ' -f 1
  else
    shasum -a 256 "$1" | cut -d ' ' -f 1
  fi
}

# A file restored from the tools cache with the right checksum is used as it is.
if [ -f "${out}" ] && [ "$(sum "${out}")" = "${sha}" ]; then
  echo "${out}: cached, SHA-256 OK"
  exit 0
fi

attempt() {
  rm -f "${out}"
  curl -fsSL --retry 5 --retry-all-errors --retry-delay 5 --connect-timeout 30 -o "${out}" "${url}"
  local actual
  actual=$(sum "${out}")
  if [ "${actual}" != "${sha}" ]; then
    echo "${url}: SHA-256 ${actual}, expected ${sha}" >&2
    return 1
  fi
  echo "${out}: SHA-256 OK"
}
export -f attempt sum
export url out sha
mkdir -p "$(dirname "${out}")"

# The URL after the function is bash's $0: it only names the attempt in retry.sh's warnings.
"${here}/retry.sh" 3 300 bash -c attempt "${url}"
