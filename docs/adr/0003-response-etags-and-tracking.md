# ADR 0003: Resource-selected response ETags

Status: Accepted; implemented and tested on .NET 8 and .NET 10.

## Context

SQL Server shadow `RowVersion` exists in EF Core's change tracker, not on the CLR entity or response DTO. The HTTP result may be `Ok(entity)`, `Ok(dto)`, or `Ok()`. Deriving a token from a DTO's `Id` alone can silently select the wrong version.

## Decision

`[ConcurrencyETag(typeof(Product))]` explicitly declares the resource whose validator the endpoint represents. On GET/HEAD, the result filter finds exactly one tracked entity of that type. The route key must match the entity's simple primary key; only a creation POST may omit it. It reads the current mapped EF concurrency token through `EntityEntry` and emits `ETag` on a successful response regardless of the result value. A matching `If-None-Match` returns 304. On POST, the SaveChanges interceptor classifies the declared target's `Added` state as creation and `Modified` or `Deleted` as mutation. A protected POST must save exactly one declared target in one SaveChanges or fail with a server error. Other protected types may be added in that save; their tokens do not determine the HTTP ETag. Successful creation or mutation emits the refreshed database token from the tracked target without another query. A DELETE or failed response has no ETag. External calls before SaveChanges may occur before precondition rejection.

On PUT/PATCH/DELETE, the same attribute requires the incoming `If-Match`. The SaveChanges interceptor compares it with the tracked entity's original token; EF Core includes that token in the SQL update predicate. A successful PUT emits the current token after SaveChanges as its response `ETag`, even with `NoContent()`, so clients can immediately reuse it. The result filter selects the tracked resource rather than a DTO association. RFC 9110 section 9.3.4 permits a validator on successful PUT only when the request representation was stored without transformation and the validator reflects it. Emitting one after a transformed PUT is a deliberate deviation from that rule; applications requiring strict conformance can obtain the token by GET instead.

The equivalent Minimal API extension is `.WithConcurrencyETag<TContext, TEntity>()`. The application must ensure the selected rowversion changes whenever the returned representation changes. Related data, localization, and computed fields may need a different validator.

A no-tracking or detached entity has no trustworthy shadow token in the change tracker. For a SQL DTO projection, the application may project a verified token and associate the exact returned object through scoped `IETagAssociation`. The filter uses that explicit association when present. It never queries the database implicitly, guesses by DTO key, or silently omits a promised ETag. Missing or ambiguous tracked resources fail clearly.

## Verification

Test native MVC and Minimal API results, including `Ok()`, `Ok(dto)`, 304, 404, stale updates, no-tracking, explicit DTO projection, multiple contexts, and refreshed SQL Server rowversion. Verify that token resolution adds no hidden SELECT.

References: [EF Core shadow properties](https://learn.microsoft.com/en-us/ef/core/modeling/shadow-properties), [RFC 9110](https://www.rfc-editor.org/rfc/rfc9110), [MVC filters](https://learn.microsoft.com/en-us/aspnet/core/mvc/controllers/filters).
