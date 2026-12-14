# ADR 0003: Response ETags and tracking limits

Status: Accepted; tracked response ETags, explicit DTO token association, and the optional AutoMapper mapping action implemented and tested.

## Context

`[GenerateETag]` must work with native controller results such as `Ok(product)` and a tracked marker entity. A shadow token is stored in EF Core's change tracker, not on the CLR object. DTOs, projections, and no-tracking results may have no recoverable token.

## Decision

For a successful native result containing one tracked marker entity, the HTTP result handler matches the exact object to an `EntityEntry` in the registered DbContext and reads its mapped token. After SaveChanges it reads the refreshed database-generated value. It emits an ETag only when the token is unambiguous and suitable for the selected representation. A matching `If-None-Match` can produce 304 on GET/HEAD.

An `AsNoTracking()` or `AsNoTrackingWithIdentityResolution()` result, `ProjectTo()` result, manual DTO projection, or detached entity does not receive an automatic ETag. Attaching such an entity does not recover its lost shadow token. Such a path may project or carry a verified token and explicitly associate it with the HTTP response without exposing it in JSON. A marker interface on a DTO does not carry an EF shadow token.

The optional AutoMapper package offers a per-map `AfterMap` action for a tracked marker source and marker DTO. It resolves the exact source instance from the selected DbContext change tracker, reads its current token, and associates the destination instance with the HTTP request. It requires DI-backed AutoMapper construction and explicit map configuration. An untracked or detached source fails clearly. `ProjectTo()` does not run `AfterMap`; its projection must include and explicitly associate a trustworthy token. Incoming DTO-to-tracked-entity mapping needs no mapping action: the interceptor validates the tracked entity's original token during SaveChanges.

Multiple matching contexts or entities require an explicit association. A promised `[GenerateETag]` with no resolvable token fails clearly; it never guesses or performs a hidden query. `NoContent` gets an ETag only when a saved resource is unambiguous and the HTTP method allows a validator.

RFC 9110 section 9.3.4 forbids validators on successful PUT responses when the request representation was transformed before storage. Automatic outgoing ETags after PUT are disabled by default, even when EF has a refreshed RowVersion. An explicit opt-in requires the host to establish that the request representation was stored unchanged and the validator reflects it. The client can issue a GET to obtain the new ETag.

SQL Server rowversion is a strong validator only when it represents all changes relevant to the selected HTTP representation. Projections, related data, localization, content negotiation, and computed fields may need another validator or opt-out.

## Verification and limits

Test tracked `Ok(product)`, refreshed eligible post-save ETags, transformed PUT without an outgoing validator, 304, 404, no-tracking, DTO and `ProjectTo` paths, detached objects, multiple contexts, and zero hidden SELECTs. Prototype native MVC result handling and Minimal API filter attachment using only public hosting hooks before promising that one DI registration installs both.

References: [EF Core shadow properties](https://learn.microsoft.com/en-us/ef/core/modeling/shadow-properties), [MVC filters](https://learn.microsoft.com/en-us/aspnet/core/mvc/controllers/filters), [Minimal API filters](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/min-api-filters).
