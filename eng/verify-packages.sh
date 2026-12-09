#!/usr/bin/env bash
# Checks the packed .nupkg/.snupkg files. Usage: eng/verify-packages.sh <package-dir> <version>
# Set REQUIRE_SOURCELINK=1 (release builds) to also require the repository URL and SourceLink data.
set -euo pipefail
export LC_ALL=C # PDBs are binary; keep grep byte-oriented

dir="${1:?usage: verify-packages.sh <package-dir> <version>}"
version="${2:?usage: verify-packages.sh <package-dir> <version>}"
root="$(cd "$(dirname "$0")/.." && pwd)"
failures=0
fail() { echo "::error::$1" >&2; failures=$((failures + 1)); }

for id in DynamicApiIntegration.Core DynamicApiIntegration.EntityFrameworkCore; do
  nupkg="$dir/$id.$version.nupkg"
  snupkg="$dir/$id.$version.snupkg"
  [[ -f "$nupkg" ]] || { fail "$nupkg is missing"; continue; }
  [[ -f "$snupkg" ]] || fail "$snupkg (symbols) is missing"

  nuspec="$(unzip -p "$nupkg" "$id.nuspec")"
  files="$(unzip -Z1 "$nupkg")"
  grep -q '<license type="expression">MIT</license>' <<<"$nuspec" || fail "$id: license is not the MIT expression"
  grep -q '<readme>README.md</readme>' <<<"$nuspec" && grep -qx 'README.md' <<<"$files" || fail "$id: package README missing"
  grep -q '<icon>icon.png</icon>' <<<"$nuspec" && grep -qx 'icon.png' <<<"$files" || fail "$id: package icon missing"
  for tfm in net8.0 net10.0; do
    grep -qx "lib/$tfm/$id.dll" <<<"$files" || fail "$id: lib/$tfm/$id.dll missing"
    grep -qx "lib/$tfm/$id.xml" <<<"$files" || fail "$id: XML docs for $tfm missing"
  done
  # Release gate (D19): until the outbox change is archived, 0.x release notes must warn that delivery is at-most-once.
  if [[ -d "$root/openspec/changes/add-transactional-outbox" && "$version" == 0.* ]]; then
    grep -q 'at-most-once' <<<"$nuspec" || fail "$id: release notes must carry the at-most-once warning for 0.x"
  fi
  if [[ "${REQUIRE_SOURCELINK:-0}" == "1" ]]; then
    grep -q '<repository type="git" url="https://' <<<"$nuspec" || fail "$id: repository URL missing (SourceLink needs a git remote)"
    pdb_strings="$(unzip -p "$snupkg" "lib/net8.0/$id.pdb" | strings)"
    grep -q '{"documents":{' <<<"$pdb_strings" || fail "$id: PDB has no SourceLink data"
  fi
done

core="$(unzip -p "$dir/DynamicApiIntegration.Core.$version.nupkg" DynamicApiIntegration.Core.nuspec 2>/dev/null || true)"
if grep -q 'Microsoft.EntityFrameworkCore' <<<"$core"; then
  fail "DynamicApiIntegration.Core depends on Microsoft.EntityFrameworkCore"
fi

if (( failures > 0 )); then
  echo "$failures package check(s) failed." >&2
  exit 1
fi
echo "Packages for $version verified."
