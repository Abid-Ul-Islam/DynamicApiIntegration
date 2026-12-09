# Releasing

Both packages (`DynamicApiIntegration.Core` and `DynamicApiIntegration.EntityFrameworkCore`) are released together
from a version tag by `.github/workflows/release.yml`.

## One-time setup: Trusted Publishing

The workflow publishes with [NuGet Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing):
there is no stored API key. At release time `NuGet/login` exchanges GitHub's OIDC token for the run for a NuGet API
key that is valid for one hour.

1. On nuget.org, open *your user name → Trusted Publishing* and add a policy for GitHub Actions:
   - Repository Owner: `Abid-Ul-Islam`
   - Repository: `DynamicApiIntegration`
   - Workflow File: `release.yml` (the file name only, without `.github/workflows/`)
   - Environment: leave empty
2. Store your nuget.org **profile name** (not your email address) as the repository secret `NUGET_USER`:
   `gh secret set NUGET_USER`.

While the repository is private, a new policy is only *temporarily active for 7 days*: nuget.org locks it to the
repository's id on the first successful publish. Create or restart the policy shortly before releasing; after the
first publish it stays active.

## Release gate (1.0 requires the outbox)

`eng/release-gate.sh` runs before anything is built. While `openspec/changes/add-transactional-outbox` had not been
archived, it only accepted 0.x pre-release tags such as `v0.1.0-preview.1` and required the at-most-once warning in
`README.md` and in the package release notes (`eng/verify-packages.sh` checked those). The change was archived on
2026-12-09, so the gate now accepts any valid version tag, including `v1.0.0`.

The SQL Server store tests need Docker. Without it they are skipped locally, but CI and the release workflow require
them (`DYNAMICAPI_REQUIRE_SQLSERVER=1`), so a release never ships with them skipped. They first ran, and passed, in
CI on 2026-12-09.

## Dry run

- Locally: `eng/release-dry-run.sh v0.1.0-preview.1` runs the gate, then build, test, pack and package checks into
  `artifacts/dry-run/<version>`. Set `REQUIRE_SOURCELINK=1` to also require SourceLink data; it reads the repository URL from the `origin` remote.
- On GitHub: run the *Release* workflow by hand with the tag and *dry-run* checked (the default).

## Publish

```sh
git tag v0.1.0-preview.1
git push origin v0.1.0-preview.1
```

The workflow then gates, builds, runs every test (SQL Server tests are required, not skipped), packs, checks the
packages (MIT license, README, icon, XML docs, symbols, SourceLink, no EF dependency in Core) and pushes the `.nupkg`
and `.snupkg` files to NuGet.org.
