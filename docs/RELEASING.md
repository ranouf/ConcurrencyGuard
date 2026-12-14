# Releasing ConcurrencyGuard

ConcurrencyGuard uses the same validated-main release flow as HealthPulse. Publication requires a separate approval in the `nuget-publish` GitHub environment. Merging a pull request alone does not publish a package.

## Prepare a version

1. Set the major and initial minor in `<Version>` in `Directory.Build.props` when starting a new release series. The release workflow computes `major.minor.patch` using HealthPulse's rule: major from the project, minor one higher than the latest tag for that major (or the initial minor if no tag exists), and patch from the commit count. The `1.0.0` project value starts the `1.0.x` series; it is not the first published package version. All four packages receive the same computed version. Add initial release notes under `## Unreleased` in `CHANGELOG.md`.
2. Review the package icon, README, supported target frameworks, dependencies, and changelog in the pull request.
3. Wait for the required `build-test-pack` check to pass. Merge the pull request into protected `main` only when the release is intended to proceed to validation.

## Validate and publish

A push to `main` runs **Publish NuGet**. It computes the version and release notes, restores with the computed version, builds, tests with SQL Server, packs all four `.nupkg` and `.snupkg` files, uploads them as artifacts, and tags the validated commit. The publish job then waits for approval in `nuget-publish`.

Inspect the uploaded archives and release notes before approving. After approval, the workflow uses NuGet.org trusted publishing to obtain a short-lived credential, publishes the packages and symbols to NuGet.org, publishes the packages to GitHub Packages, and creates a GitHub Release containing the archives and notes. Configure the NuGet.org trusted publisher for owner `ranouf`, repository `ConcurrencyGuard`, workflow file `release.yml`, and environment `nuget-publish` before the first approval.

GitHub Packages initially creates packages with private visibility. After publication, check that all four packages are linked to this repository and set their visibility to public if they should be discoverable there. This is separate from their NuGet.org visibility.

To validate an existing tag without publishing, run **Publish NuGet** manually with that tag and `publish=false`. To retry a failed publication, run it with the same tag and `publish=true`; the environment approval still applies. The workflow rejects a tag whose commit is not on `main`.

Do not move a release tag to another commit or reuse a version for changed package contents. Make a new version instead.
