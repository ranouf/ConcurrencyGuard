# Releasing ConcurrencyGuard

ConcurrencyGuard uses a validated-main release flow. A successful release publishes automatically from the `nuget-publish` GitHub environment. The environment name remains part of the NuGet.org Trusted Publishing policy.

Dependabot checks NuGet project dependencies and GitHub Actions weekly and groups their version updates into one pull request against `main`. Security updates may arrive separately. EF Core major versions are pinned to preserve the supported EF Core 8 and 10 package lines. Major updates to SourceLink and Swashbuckle are also excluded until their .NET 8 and OpenAPI compatibility can be reviewed; their minor and patch updates remain eligible. The required `build-test-pack` check runs formatting, .NET 8 and .NET 10 unit and SQL Server integration tests, and package creation. After that check succeeds, the automation merges only the exact validated head of a ready Dependabot pull request and dispatches one release workflow. A failing check leaves the pull request open for correction. A pull request behind `main` waits for Dependabot to update it and run validation again. This library has no browser interface, so browser tests are not part of its validation.

When validation, automatic merging, or publication fails, `notify-failure.yml` creates an issue assigned to `ranouf` with the failed steps and run link. GitHub sends the corresponding email according to the account's issue notification settings.

## Prepare a version

1. Set the major and initial minor in `<Version>` in `Directory.Build.props` when starting a new release series. The release workflow computes `major.minor.patch` using HealthPulse's rule: major from the project, minor one higher than the latest tag for that major (or the initial minor if no tag exists), and patch from the commit count. The `1.0.0` project value starts the `1.0.x` series; it is not the first published package version. All four packages receive the same computed version. Add initial release notes under `## Unreleased` in `CHANGELOG.md`.
2. Review the package icon, README, supported target frameworks, dependencies, and changelog in the pull request.
3. Wait for the required `build-test-pack` check to pass. A normal pull request is merged by a maintainer; a ready Dependabot pull request is merged automatically after the check succeeds.

## Validate and publish

Merging an ordinary maintenance pull request does not publish a new NuGet version. An automatic Dependabot merge dispatches **Publish NuGet** once for the grouped update. A maintainer can dispatch it manually from `main` with no tag and `publish=true` when a code release is intended. The workflow computes the version and release notes, restores with the computed version, builds, tests with SQL Server, verifies all four `.nupkg` and `.snupkg` files, uploads them as artifacts, and tags the validated commit.

After validation, the workflow uses NuGet.org trusted publishing to obtain a short-lived credential, publishes the packages and symbols to NuGet.org, publishes the packages to GitHub Packages, and creates a GitHub Release containing the archives and notes. The NuGet.org trusted publisher is scoped to owner `ranouf`, repository `ConcurrencyGuard`, workflow file `release.yml`, and environment `nuget-publish`.

GitHub Packages initially creates packages with private visibility. After publication, check that all four packages are linked to this repository and set their visibility to public if they should be discoverable there. This is separate from their NuGet.org visibility.

To validate an existing tag without publishing, run **Publish NuGet** manually with that tag and `publish=false`. To retry a failed publication, run it with the same tag and `publish=true`. To publish the current `main`, dispatch the workflow without a tag and set `publish=true`. The workflow rejects a tag whose commit is not on `main`.

Do not move a release tag to another commit or reuse a version for changed package contents. Make a new version instead.
