# Changelog

The major number is changed manually, the minor number advances after each release, and the patch number follows the commit count, as in HealthPulse. These numbers do not encode Semantic Versioning compatibility guarantees.

## Unreleased

Minor release for .NET 8 and .NET 10.

- Protect annotated POST mutations automatically from EF Core's `Modified` or `Deleted` state; creation POSTs with `Added` need no `If-Match` and reject one if supplied.
- Return the refreshed, tracked database ETag after successful PUT and POST, including 204 PUT and 201 POST responses, without an extra query.
- Document required POST mutation headers and successful PUT/POST ETags in OpenAPI.
- Require a route key for existing protected resources and remove route-free conditional PUT creation.
- Verify controller and Minimal API behavior and compare returned ETags with SQL Server rowversions.
