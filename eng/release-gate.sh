#!/usr/bin/env bash
# Release gate (design decision D19). Usage: eng/release-gate.sh <tag>, e.g. v0.1.0-preview.1
# Prints the package version on success; exits non-zero with a reason otherwise.
set -euo pipefail

tag="${1:?usage: release-gate.sh <tag>}"
root="$(cd "$(dirname "$0")/.." && pwd)"
version="${tag#v}"

semver='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z.-]+)?$'
if [[ ! "$version" =~ $semver ]]; then
  echo "::error::Release gate: tag '$tag' is not v<major>.<minor>.<patch>[-prerelease]." >&2
  exit 1
fi
major="${BASH_REMATCH[1]}"
prerelease="${BASH_REMATCH[4]}"

if [[ -d "$root/openspec/changes/add-transactional-outbox" ]]; then
  if (( major >= 1 )); then
    echo "::error::Release gate (D19): $version is not allowed. Version 1.0.0 and later require the transactional outbox, but openspec/changes/add-transactional-outbox is not archived yet. Release a 0.x preview instead." >&2
    exit 1
  fi
  if [[ -z "$prerelease" ]]; then
    echo "::error::Release gate (D19): $version must be a pre-release (for example $version-preview.1) until the transactional outbox ships." >&2
    exit 1
  fi
  if ! grep -q "delivery is at-most-once" "$root/README.md"; then
    echo "::error::Release gate (D19): README.md must carry the at-most-once delivery warning for 0.x releases." >&2
    exit 1
  fi
fi

echo "$version"
