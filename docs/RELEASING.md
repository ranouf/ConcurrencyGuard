# Releasing ConcurrencyGuard

ConcurrencyGuard uses the same validated-main release flow as HealthPulse. Publication requires a separate approval in the `nuget-publish` GitHub environment. Merging a pull request alone does not publish a package.

## Prepare a version

1. Update `<Version>` and `<PackageReleaseNotes>` in `Directory.Build.props`, the installation version in `README.md`, and the matching section in `CHANGELOG.md`. All four packages share the same SemVer version. The initial version is `0.1.0-preview.1`.
2. Review the package icon, README, supported target frameworks, dependencies, and changelog in the pull request.
3. Wait for the required `build-test-pack` check to pass. Merge the pull request into protected `main` only when the release is intended to proceed to validation.

## Validate and publish

A push to `main` runs **Publish NuGet**. It validates the version and release notes, restores, builds, tests with SQL Server, packs all four `.nupkg` and `.snupkg` files, uploads them as artifacts, and tags the validated commit. The publish job then waits for approval in `nuget-publish`.

Inspect the uploaded archives and release notes before approving. After approval, the workflow uses NuGet.org trusted publishing to obtain a short-lived credential, publishes the packages and symbols to NuGet.org, publishes the packages to GitHub Packages, and creates a GitHub Release containing the archives and notes. Configure the NuGet.org trusted publisher for owner `ranouf`, repository `ConcurrencyGuard`, workflow file `release.yml`, and environment `nuget-publish` before the first approval.

GitHub Packages initially creates packages with private visibility. After publication, check that all four packages are linked to this repository and set their visibility to public if they should be discoverable there. This is separate from their NuGet.org visibility.

To validate an existing tag without publishing, run **Publish NuGet** manually with that tag and `publish=false`. To retry a failed publication, run it with the same tag and `publish=true`; the environment approval still applies. The workflow rejects a tag whose version differs from `Directory.Build.props` or whose commit is not on `main`.

Do not move a release tag to another commit or reuse a version for changed package contents. Make a new version instead.
