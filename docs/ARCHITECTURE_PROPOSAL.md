# ConcurrencyGuard technical reference

This document describes the current implementation. The same two-call registration is used on .NET 8 and .NET 10. For application setup and runnable examples, see the [consumer guide](../README.md).

## Developer contract

```csharp
public interface IConcurrencyEntity { }

public class Product : IConcurrencyEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

builder.Services.AddConcurrencyGuard<ApplicationDbContext>();
builder.Services.AddDbContext<ApplicationDbContext>((services, options) =>
    options.UseSqlServer(connectionString).UseConcurrencyGuard(services));
```

The marker adds no CLR member or base class. The SQL Server model convention adds a shadow `byte[]` `RowVersion` configured as a rowversion unless the mapped entity already has an explicit concurrency token. The convention respects existing CLR properties and configuration-source precedence. It must run for design-time migrations as well as runtime models.

```csharp
[HttpGet("{id}")]
[ConcurrencyETag(typeof(Product))]
public async Task<IActionResult> Get(Guid id)
{
    var product = await db.Products.FindAsync(id);
    return product is null ? NotFound() : Ok(product);
}

[HttpPut("{id}")]
[ConcurrencyETag(typeof(Product))]
public async Task<IActionResult> Put(Guid id, ProductDto input)
{
    var product = await db.Products.FindAsync(id);
    if (product is null) return NotFound();
    product.Name = input.Name;
    await db.SaveChangesAsync();
    return NoContent();
}
```

The one attribute identifies the resource for both HTTP directions. GET/HEAD send its current token in the response `ETag`, independent of the action result value. PUT/PATCH/DELETE require the client's `If-Match`. On POST, the SaveChanges interceptor uses EF Core state: `Added` permits creation without `If-Match`, while `Modified` or `Deleted` requires it. Successful POST responses send the refreshed token for one tracked resource. Native ASP.NET Core result methods remain intact. The Minimal API equivalent is `.WithConcurrencyETag<TContext, TEntity>()` on each relevant endpoint.

## Packages and boundaries

| Package | Responsibility |
| --- | --- |
| `ConcurrencyGuard.Core` | ETag parsing, serialization, and strong/weak comparison |
| `ConcurrencyGuard.EntityFrameworkCore` | Marker, convention, metadata token resolver, SaveChanges interceptor |
| `ConcurrencyGuard.AspNetCore` | Registration, request state, controller and Minimal API filters, ProblemDetails |
| `ConcurrencyGuard.OpenApi` | Conditional header and response documentation on opted-in endpoints |

The EF layer does not depend on `HttpContext`; the HTTP layer performs no implicit database query. EF Core's tracked original token remains in the SQL UPDATE/DELETE predicate for atomic concurrency validation. The interceptor checks the incoming precondition before writing. It does not retry, overwrite, or call SaveChanges itself.

An optional `IConcurrencyGuardInterceptor` registered through `AddConcurrencyGuard<TContext>(options => options.AddInterceptor<T>())` observes request, pre-save, response, and HTTP 412 phases. Registration is scoped per DbContext type; the same DI instance receives all phases in a request. The EF observer callback has separate synchronous and asynchronous methods. It receives read-only snapshots and cannot return a replacement token or suppress validation. Observer exceptions propagate; an observer that writes to an external audit store after SaveChanges must account for a database operation that may already be committed.

## Response token selection

For a successful GET/HEAD/POST/PUT, the attribute uses the declared mapped entity type and route key (`id` by default) to find exactly one tracked entity. The route key must match the entity's simple primary key. Only a creation POST may omit the route key; its saved entity must be unique among tracked entries of the declared type. The handler reads the refreshed token through EF metadata and `EntityEntry`, without an extra query. It can send an ETag for `Ok(entity)`, `Ok(dto)`, or `Ok()` without reading a token from the response body. It fails clearly when the tracked resource is missing or ambiguous, and emits no ETag for DELETE, 404, or error responses.

A no-tracking query, detached result, or direct SQL DTO projection has no recoverable shadow value in EF's change tracker. The application can project a verified token and associate the exact returned object with `IETagAssociation`, without exposing the token in JSON. No token is guessed from a DTO key. Multiple contexts require explicit `ContextType` selection. The application must ensure the rowversion changes whenever the selected HTTP representation changes.

`If-None-Match` on GET/HEAD can return 304. Missing required `If-Match` returns 428, malformed syntax 400, and a failed precondition 412. Successful PUT responses emit the refreshed tracked EF token in `ETag`, including on 204 responses, so the client can use it for the next `If-Match` without a GET. This intentionally differs from RFC 9110 section 9.3.4 when an application transforms the incoming PUT representation. The application may still provide a GET when a client needs the updated representation.

For a protected POST, EF state decides whether the declared target is a creation (`Added`) or mutation (`Modified`/`Deleted`). A mutation requires a route key and `If-Match`; creation omits `If-Match` and may omit a route key. An `If-Match` supplied for creation returns 412. Exactly one declared target must be saved in one SaveChanges; otherwise the request fails with a server error. Other protected entity types may be added in that save without becoming HTTP ETag targets. A second modified or deleted protected entity is rejected before writing. EF Core still includes concurrency tokens in its SQL predicates. An external call before SaveChanges may already have occurred when precondition validation fails.

## Limits

The first version supports one protected modified entity and one effective protected SaveChanges per HTTP mutation. Background saves retain normal EF Core optimistic concurrency. `ExecuteUpdate`, `ExecuteDelete`, raw SQL, bulk writes, context pooling, and detached updates bypass the automatic SaveChanges path. An independent design-time factory must call `UseConcurrencyGuard()`; factory-created runtime contexts require separate validation.

CI restores, builds, checks formatting, tests against SQL Server, and packs the four NuGet packages. Publication is manual behind a GitHub environment.
