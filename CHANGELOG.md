# Changelog

The major number is changed manually, the minor number advances after each release, and the patch number follows the commit count, as in HealthPulse. These numbers do not encode Semantic Versioning compatibility guarantees.

## Unreleased

Initial release for .NET 8 and .NET 10.

- Discover mapped `IConcurrencyEntity` entities and configure SQL Server shadow `RowVersion` properties when no explicit concurrency token exists. Existing CLR rowversions and explicitly configured tokens remain supported.
- Validate `If-Match` against EF Core's original token before `SaveChanges`, with an atomic SQL concurrency check. Return 400 for malformed preconditions, 428 when required, and 412 for stale tokens or database conflicts.
- Generate response ETags for controller and Minimal API GET, HEAD, and eligible POST endpoints without changing native result methods. Support `If-None-Match` and 304 responses.
- Support tracked DTO responses and explicit `IETagAssociation` for no-tracking projections. No hidden database query is made to generate a response token.
- Add scoped `IConcurrencyGuardInterceptor` observation callbacks for request, save, response, and conflict events.
- Add optional OpenAPI descriptions for guarded endpoints on .NET 8 and .NET 10.
- Add SQL Server integration tests for conventions, migrations, stale and concurrent updates, HTTP behavior, multiple contexts, and background saves.

The initial release supports one protected modified entity and one effective protected `SaveChanges` per HTTP mutation. Context pooling, runtime DbContext factories, detached updates, and bulk write APIs are outside the automatic interception path.
