# Releasing

Both packages (`DynamicApiIntegration.Core` and `DynamicApiIntegration.EntityFrameworkCore`) are released together
from a version tag by `.github/workflows/release.yml`.

## One-time setup

1. Create a NuGet.org API key scoped to push `DynamicApiIntegration.*`.
2. Store it as the repository secret `NUGET_API_KEY`.

## Release gate (1.0 requires the outbox)

`eng/release-gate.sh` runs before anything is built. While `openspec/changes/add-transactional-outbox` had not been
archived, it only accepted 0.x pre-release tags such as `v0.1.0-preview.1` and required the at-most-once warning in
`README.md` and in the package release notes (`eng/verify-packages.sh` checked those). The change was archived on
2026-12-09, so the gate now accepts any valid version tag, including `v1.0.0`.

The SQL Server store tests have not run yet: the development machine has no Docker. The release workflow requires
them (`DYNAMICAPI_REQUIRE_SQLSERVER=1`), so the first release run, or the first CI run after pushing, is where they
first run.

## Dry run

- Locally: `eng/release-dry-run.sh v0.1.0-preview.1` runs the gate, then build, test, pack and package checks into
  `artifacts/dry-run/<version>`. Set `REQUIRE_SOURCELINK=1` to also require SourceLink data; that needs a git remote.
- On GitHub: run the *Release* workflow by hand with the tag and *dry-run* checked (the default).

## Publish

```sh
git tag v0.1.0-preview.1
git push origin v0.1.0-preview.1
```

The workflow then gates, builds, runs every test (SQL Server tests are required, not skipped), packs, checks the
packages (MIT license, README, icon, XML docs, symbols, SourceLink, no EF dependency in Core) and pushes the `.nupkg`
and `.snupkg` files to NuGet.org.
