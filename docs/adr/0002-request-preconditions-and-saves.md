# ADR 0002: Request preconditions and atomic saves

Status: Accepted; initial interceptor and HTTP precondition handling implemented and tested.

## Context

The developer registers `AddConcurrencyGuard<ApplicationDbContext>()` and uses ordinary EF Core SaveChanges calls. Controllers, managers, and repositories must not call a concurrency helper. A preliminary ETag comparison alone cannot prevent a race.

## Decision

The HTTP integration parses `If-Match` into request-scoped state behind a Core abstraction, so the EF package does not depend on `HttpContext`. The registered `SaveChangesInterceptor` inspects tracked marker entries after change detection and resolves tokens through EF metadata and `EntityEntry.Property(...).OriginalValue`, including shadow values. For POST, an `Added` entity is a creation without `If-Match`; a `Modified` or `Deleted` entity requires `If-Match`, as do protected PUT/PATCH/DELETE updates. An `Added` entity with `If-Match` returns 412. The interceptor validates the client's ETag against a trustworthy original token with strong comparison. A tracked entity normally needs no original-value rewrite. An explicit detached-token strategy must supply a verified value before saving. EF Core must include the original value in the SQL UPDATE/DELETE predicate. A concurrent database change produces a concurrency exception and maps to 412 only when the failed entry is the resource whose HTTP precondition was evaluated. Missing required preconditions yield 428.

One request ETag belongs to one declared target identified independently of the header value. A mutation requires its primary key in the route; only a creation POST may omit it. Exactly one target may be changed in one protected SaveChanges. Other protected types may be added in the same save without becoming HTTP targets; additional modified or deleted protected entries and changes in another guarded DbContext remain unsupported. `If-Match: *` checks existence rather than a specific version, so a later EF conflict does not automatically prove that precondition failed. Background operations without HTTP context use ordinary EF Core concurrency semantics without requiring a header. A protected POST without its target save or with a second protected save is a server error. A failure after an earlier committed save or an external call cannot undo that work. In particular, an external call before SaveChanges occurs even if precondition validation then fails. The interceptor neither queries the database, calls SaveChanges, retries, nor overwrites changes. `ExecuteUpdate`, `ExecuteDelete`, direct SQL, and unregistered DbContexts are outside this interception path.

## Verification and limits

Test two-client races on SQL Server and inspect the generated SQL predicate. Test multiple modified entities, multiple DbContexts, background jobs, request isolation, wildcard matching, no-op updates, missing and successive saves, disabled automatic change detection, unrelated conflict classification, synchronous and asynchronous SaveChanges, and transactions. Prototype the registration, including interceptor scoping and ASP.NET exception handling, before implementing the full pipeline.

References: [EF Core concurrency](https://learn.microsoft.com/en-us/ef/core/saving/concurrency), [EF Core interceptors](https://learn.microsoft.com/en-us/ef/core/logging-events-diagnostics/interceptors), [RFC 9110 preconditions](https://www.rfc-editor.org/rfc/rfc9110.html#section-13).
