# ADR 0005: Route-free resources and conditional creation

Status: Accepted; implemented for MVC and Minimal APIs.

## Context

A collection replaced by one PUT and a resource scoped to the authenticated user may have no primary key in the URL. A PUT may also create that resource for the first time. Existing route-key matching and `If-Match` alone cannot express these cases.

## Decision

Endpoints explicitly set `RouteKey = ""` or `routeKey: ""`. They must track exactly one entity of the declared type; application code selects the logical resource, including the authenticated user's scope. ConcurrencyGuard performs no lookup. A collection uses one persistent, protected version row updated in the same transaction as its members. Each writer, including a background writer, must advance that row.

An endpoint that may insert opts into `AllowCreateIfAbsent = true` or `allowCreateIfAbsent: true`. The client supplies `If-None-Match: *` for creation and `If-Match` for update. The SaveChanges interceptor evaluates the former against an Added entity and the latter against a Modified or Deleted entity. The wrong operation returns 412. Missing and malformed preconditions return 428 and 400. A database unique constraint on the resource's logical identity is required for the concurrent insertion race. The application maps violation of that specific constraint to 412; other uniqueness conflicts retain their own meaning. The library does not classify provider-specific exceptions.

Successful PUT emits the refreshed ETag after creation or update. A dedicated GET can still return the current resource representation and its token. Its ETag must represent the selected resource, not unrelated fields in a broader profile response.

## Limits and verification

Only one protected modified or added entity and one protected SaveChanges are supported per HTTP mutation. The route-free mode relies on application selection of the correct tracked entity. Tests cover MVC and Minimal APIs, stale collection versions, creation, update, malformed or missing headers, and OpenAPI metadata with anonymous sample data. SQL Server rowversion and migration behavior remain covered by the existing SQL Server suite when a server is configured.

References: [RFC 9110 If-Match](https://www.rfc-editor.org/rfc/rfc9110.html#section-13.1.1), [RFC 9110 If-None-Match](https://www.rfc-editor.org/rfc/rfc9110.html#section-13.1.2).
