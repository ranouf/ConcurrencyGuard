# ConcurrencyGuard architecture proposal

Status: accepted architecture, preview implementation. The same two-call registration is used on .NET 8 and .NET 10.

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

The one attribute identifies the resource for both HTTP directions. GET/HEAD send its current token in the response `ETag`, independent of the action result value. PUT/PATCH/DELETE require the client's `If-Match`. POST can send the refreshed token for one tracked resource. Native ASP.NET Core result methods remain intact. The Minimal API equivalent is `.WithConcurrencyETag<TContext, TEntity>()` on each relevant endpoint.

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

For a successful GET/HEAD/POST, the attribute uses the declared mapped entity type and the route key (`id` by default) to find exactly one tracked entity. If the route key exists, it must match the entity's simple primary key. With no route key, the entity must be unique among tracked entries of the declared type. The handler reads the current token through EF metadata and `EntityEntry`. It can therefore send an ETag for `Ok(entity)`, `Ok(dto)`, or `Ok()` without reading a token from the response body. It fails clearly when the tracked resource is missing or ambiguous, and emits no ETag for 404 or error responses.

A no-tracking query, detached result, or direct SQL DTO projection has no recoverable shadow value in EF's change tracker. The application can project a verified token and associate the exact returned object with `IETagAssociation`, without exposing the token in JSON. No token is guessed from a DTO key. Multiple contexts require explicit `ContextType` selection. The application must ensure the rowversion changes whenever the selected HTTP representation changes.

`If-None-Match` on GET/HEAD can return 304. Missing required `If-Match` returns 428, malformed syntax 400, and a failed precondition 412. RFC 9110 section 9.3.4 prohibits an automatic ETag on a successful PUT when the request representation was transformed before storage, so the unified attribute does not emit one on PUT.

## Limits and verification

The first version supports one protected modified entity and one effective protected SaveChanges per HTTP mutation. Background saves retain normal EF Core optimistic concurrency. `ExecuteUpdate`, `ExecuteDelete`, raw SQL, bulk writes, context pooling, and detached updates bypass the automatic SaveChanges path. An independent design-time factory must call `UseConcurrencyGuard()`; factory-created runtime contexts require separate validation.

Tests on .NET 8 and .NET 10 cover marker discovery, SQL Server shadow/CLR rowversion and migration operations, atomic stale/concurrent updates, native controller and Minimal API results, `Ok()` and DTO responses, 304/400/412/428/404, explicit no-tracking token association, multiple contexts, and background operations. CI restores, builds, checks formatting, tests with SQL Server, and packs the four NuGet packages. Publication is manual behind a GitHub environment.

See [ADR 0003](adr/0003-response-etags-and-tracking.md) for response token selection and [ADR 0004](adr/0004-registration-and-hosting.md) for EF Core registration.
