# Releasing

Both packages (`DynamicApiIntegration.Core` and `DynamicApiIntegration.EntityFrameworkCore`) are released together
from a version tag by `.github/workflows/release.yml`.

## One-time setup

1. Create a NuGet.org API key scoped to push `DynamicApiIntegration.*`.
2. Store it as the repository secret `NUGET_API_KEY`.

## Release gate (1.0 requires the outbox)

`eng/release-gate.sh` runs before anything is built. While `openspec/changes/add-transactional-outbox` has not been
archived, it only accepts 0.x pre-release tags such as `v0.1.0-preview.1`, and it requires the at-most-once warning
in `README.md`. Tags of 1.0.0 or later, including `v1.0.0-rc.1`, are refused. The package release notes carry the
same warning, and `eng/verify-packages.sh` checks for it.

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
