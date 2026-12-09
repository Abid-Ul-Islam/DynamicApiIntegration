#!/usr/bin/env bash
# Runs the release workflow's steps locally without pushing: gate, build, test, pack, verify.
# Usage: eng/release-dry-run.sh <tag> [--skip-tests]
set -euo pipefail

tag="${1:?usage: release-dry-run.sh <tag> [--skip-tests]}"
root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root"

version="$(eng/release-gate.sh "$tag")"
echo "Release gate passed: $version"

out="$root/artifacts/dry-run/$version"
rm -rf "$out"
dotnet build DynamicApiIntegration.sln --configuration Release -p:Version="$version"
if [[ "${2:-}" != "--skip-tests" ]]; then
  dotnet test DynamicApiIntegration.sln --configuration Release --no-build --blame-hang-timeout 5m
fi
dotnet pack DynamicApiIntegration.sln --configuration Release --no-build -p:Version="$version" -o "$out"
eng/verify-packages.sh "$out" "$version"
echo "Dry run complete: $version packed to $out; nothing was pushed."
