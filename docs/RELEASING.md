# Releasing ConcurrencyGuard

The source and CI structure follows HealthPulse's nonbusiness layout. ConcurrencyGuard intentionally uses an explicit SemVer prerelease version and manual publication.

1. Update `<Version>` in `Directory.Build.props` and `CHANGELOG.md` in a pull request.
2. Wait for the protected `main` CI check to pass after merge.
3. Create a tag `v<Version>` on that validated commit.
4. Run **Release packages** with the existing tag and `publish=false`. Inspect the three `.nupkg` and `.snupkg` artifacts.
5. Configure a NuGet.org trusted publisher for repository `ranouf/ConcurrencyGuard` and workflow `release.yml`, scoped to the `nuget-publish` GitHub environment. Run the same workflow with `publish=true` when publication is approved.

The release job rebuilds, tests with SQL Server, and packs from the tagged commit before requesting a short-lived NuGet credential. It does not publish on pushes to `main`. A failed publication can be retried with the same tag; `--skip-duplicate` avoids republishing a completed package.

Do not retag a different commit with the same version. If package contents need a correction, release a new version.
