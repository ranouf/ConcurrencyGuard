# ConcurrencyGuard

ConcurrencyGuard adds EF Core optimistic concurrency and HTTP ETags to ASP.NET Core applications on .NET 8 and .NET 10. For SQL Server, mapped entities implementing the empty `IConcurrencyEntity` marker receive a shadow `RowVersion` unless an explicit concurrency token already exists. No base class or CLR `RowVersion` property is required.

## Install

Most applications need `ConcurrencyGuard.AspNetCore` and the EF Core SQL Server provider:

```bash
dotnet add package ConcurrencyGuard.AspNetCore
dotnet add package Microsoft.EntityFrameworkCore.SqlServer --version 10.0.16
```

The commands above are for a .NET 10 application. Use SQL Server provider version `8.0.34` for .NET 8. The ASP.NET Core package brings in `ConcurrencyGuard.EntityFrameworkCore` and `ConcurrencyGuard.Core`. Install `ConcurrencyGuard.OpenApi` at the same version only if your application generates OpenAPI documents. All four packages target .NET 8 and .NET 10.

## Registration

```csharp
using ConcurrencyGuard.AspNetCore;
using ConcurrencyGuard.EntityFrameworkCore;

builder.Services.AddConcurrencyGuard<ApplicationDbContext>();
builder.Services.AddDbContext<ApplicationDbContext>((services, options) =>
    options.UseSqlServer(connectionString).UseConcurrencyGuard(services));
```

The same setup works on .NET 8 and .NET 10. Independent design-time factories must call `UseConcurrencyGuard()` in their EF options. Context pooling and factory-created contexts are not yet supported.

### Optional observation interceptor

Register a scoped observer in `Program.cs` when you want audit records, metrics, or breakpoints:

```csharp
builder.Services.AddConcurrencyGuard<ApplicationDbContext>(options =>
    options.AddInterceptor<MyGuardInterceptor>());
```

Add this class to the application:

```csharp
using ConcurrencyGuard;

public sealed class MyGuardInterceptor(ILogger<MyGuardInterceptor> logger)
    : ConcurrencyGuardInterceptor
{
    public override ValueTask OnRequestAsync(
        ConcurrencyRequestContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Request {Method} {Entity} {Key}",
            context.HttpMethod, context.EntityType.Name, context.ResourceKey);
        return ValueTask.CompletedTask;
    }

    public override void OnSavingChanges(ConcurrencySaveContext context) =>
        LogSave(context);

    public override ValueTask OnSavingChangesAsync(
        ConcurrencySaveContext context, CancellationToken cancellationToken)
    {
        LogSave(context);
        return ValueTask.CompletedTask;
    }

    public override ValueTask OnResponseAsync(
        ConcurrencyResponseContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Response {Status} {Entity} {Key}",
            context.StatusCode, context.EntityType.Name, context.ResourceKey);
        return ValueTask.CompletedTask;
    }

    public override ValueTask OnConflictAsync(
        ConcurrencyConflictContext context, CancellationToken cancellationToken)
    {
        logger.LogWarning("Conflict {Kind} {Entity} {Key}",
            context.Kind, context.EntityType.Name, context.ResourceKey);
        return ValueTask.CompletedTask;
    }

    private void LogSave(ConcurrencySaveContext context) =>
        logger.LogInformation("Saving {Operation} {Entity} {Key}",
            context.Operation, context.EntityType.Name, context.ResourceKey);
}
```

The no-op `ConcurrencyGuardInterceptor` base class lets you override only the callbacks you need. Alternatively, implement `IConcurrencyGuardInterceptor` directly. One scoped instance receives the applicable callbacks. `OnSavingChanges` runs for synchronous saves; `OnSavingChangesAsync` runs for asynchronous saves, including background operations. HTTP callbacks only run for guarded endpoints. Callback contexts are read-only snapshots. They cannot change the selected token, suppress an EF write, or turn off `If-Match` validation. An observer exception propagates and can abort the operation; keep response observers free of fallible external writes because the database may already be committed.

## One attribute for reads and writes

```csharp
public class Product : IConcurrencyEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public record ProductDto(Guid Id, string Name);

[HttpGet("{id}")]
[ConcurrencyETag(typeof(Product))]
public async Task<IActionResult> Get(Guid id)
{
    var product = await db.Products.FindAsync(id);
    return product is null ? NotFound() : Ok(new ProductDto(product.Id, product.Name));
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

On GET/HEAD, the attribute reads `Product`'s current token from the EF Core change tracker and adds `ETag` to the response. It works with `Ok(product)`, `Ok(dto)`, or `Ok()`; the DTO does not need a token property. A matching `If-None-Match` returns 304. Send the returned `ETag` unchanged as `If-Match` on PUT/PATCH/DELETE: missing returns 428, stale returns 412, and malformed returns 400. EF Core also checks the original token atomically in its SQL update. A successful PUT returns the refreshed database token in its `ETag` response header, including with `NoContent()`. The client can use that value as the next `If-Match` without another GET. GET remains available when the client needs the updated representation. PATCH and DELETE do not emit a new ETag automatically.

For a POST annotated with `[ConcurrencyETag(typeof(Product))]`, ConcurrencyGuard uses EF Core's tracked entity state at SaveChanges. An `Added` entity needs no incoming `If-Match` and returns its database-generated ETag after creation. A `Modified` or `Deleted` entity requires `If-Match`; a missing header returns 428, a malformed header 400, and a stale token 412. A successful modification POST returns the refreshed ETag. Sending `If-Match` for an `Added` entity returns 412. The same behavior applies to `.WithConcurrencyETag<ApplicationDbContext, Product>()` in Minimal APIs. One protected entity and one protected SaveChanges are supported per request. Validation of a stale token occurs at SaveChanges; if a POST performs an external operation before saving, that operation can run before a 412 response. Applications can use an early check when this matters, while retaining the atomic SaveChanges check.

This is an intentional API choice for clients that need the next concurrency token without an extra read. RFC 9110 section 9.3.4 permits an `ETag` on a successful PUT only when the request representation was stored without transformation. Applications that transform PUT DTOs should account for this difference from strict HTTP semantics.

The route parameter `id`, when present, must match the tracked entity's simple primary key. Otherwise, exactly one entity of the declared type must be tracked. Missing or ambiguous resources fail clearly; ConcurrencyGuard makes no hidden database query. Set `ContextType` on the attribute when more than one guarded DbContext is registered.

### Resources without a route ID

Set `RouteKey = ""` for a controller action or `routeKey: ""` for a Minimal API endpoint. The endpoint must load exactly one protected entity into its DbContext. ConcurrencyGuard matches that tracked entity by type and does not infer a resource from the response body. The application remains responsible for selecting the correct resource for the authenticated user. A GET that returns 404 has no ETag.

For a collection replaced as a unit, use one persistent version row implementing `IConcurrencyEntity`. The GET must track that row and emit its ETag. Every mutation of the collection, including background work, must update the version row in the same database transaction as the collection rows. Keep the individual collection rows outside the protected marker when a single save modifies several of them. A calculated hash or a token read before a separate write does not provide atomic conflict detection.

For a resource that may be created by PUT, opt in explicitly:

```csharp
[HttpPut("/me/external-handle")]
[ConcurrencyETag(typeof(ExternalHandle), RouteKey = "", AllowCreateIfAbsent = true)]
public async Task<IActionResult> PutHandle(string handle)
{
    var row = await db.ExternalHandles.SingleOrDefaultAsync(x => x.UserId == currentUserId);
    if (row is null)
    {
        db.ExternalHandles.Add(new ExternalHandle { UserId = currentUserId, Handle = handle });
        await db.SaveChangesAsync();
        return StatusCode(201);
    }
    row.Handle = handle;
    await db.SaveChangesAsync();
    return NoContent();
}
```

The client sends `If-None-Match: *` for first creation and `If-Match: "<etag>"` for later updates. Missing, malformed, conflicting, and stale preconditions return 428, 400, 400, and 412 respectively. `If-Match` cannot authorize creation; `If-None-Match: *` cannot authorize an update. Add a database unique constraint for the logical identity (for example, user ID plus provider), and map a concurrent insertion that violates that specific constraint to 412 in the application. Other unique constraints may represent different errors. ConcurrencyGuard does not issue an existence query or classify provider-specific unique-constraint exceptions. A dedicated GET for this resource is preferable when the surrounding profile response contains unrelated fields.

Minimal APIs use `.WithConcurrencyETag<ApplicationDbContext, ExternalHandle>(routeKey: "", allowCreateIfAbsent: true)`. Successful PUT responses include the refreshed ETag, whether they created or updated the resource.

## Minimal APIs

```csharp
app.MapGet("/products/{id}", async (Guid id, ApplicationDbContext db) =>
{
    var product = await db.Products.FindAsync(id);
    return product is null ? Results.NotFound() : Results.Ok();
}).WithConcurrencyETag<ApplicationDbContext, Product>();

app.MapPut("/products/{id}", UpdateProduct)
   .WithConcurrencyETag<ApplicationDbContext, Product>();
```

The extension has the same method-dependent behavior as the controller attribute. Attach it to each relevant endpoint.

## DTOs and no-tracking queries

A response DTO can be produced by any mapping code. When its source entity remains tracked, the endpoint attribute selects that entity and reads its token, regardless of the returned value. The application must ensure the selected rowversion changes whenever the response representation changes.

`AsNoTracking()`, detached entities, and SQL projections do not leave a trustworthy shadow value in the change tracker. In those cases, project the token and associate the exact response object:

```csharp
var row = await db.Products.AsNoTracking()
    .Where(product => product.Id == id)
    .Select(product => new
    {
        Dto = new ProductDto(product.Id, product.Name),
        Token = EF.Property<byte[]>(product, "RowVersion")
    })
    .SingleOrDefaultAsync();

if (row is null) return NotFound();

etagAssociation.Associate(row.Dto, row.Token);
return Ok(row.Dto);
```

Inject the scoped `IETagAssociation` as `etagAssociation`. The association applies to that same object instance in the result; it does not apply to `Ok()` because there is no response object. This adds no hidden query and does not expose `RowVersion` in JSON. Verify that the token belongs to the requested resource and changes whenever the response representation changes. A response without a tracked resource or an associated token fails rather than inventing an ETag.

One protected `SaveChanges` and one modified protected entity are supported per HTTP mutation. Background saves retain EF Core's usual optimistic concurrency behavior. `ExecuteUpdate`, `ExecuteDelete`, raw SQL, bulk writes, context pooling, and detached updates are outside the automatic interception path.

## OpenAPI

The optional `ConcurrencyGuard.OpenApi` package documents only endpoints using `[ConcurrencyETag]` or `.WithConcurrencyETag()`. Call `builder.Services.AddConcurrencyGuardOpenApi()`. It uses native ASP.NET Core OpenAPI on .NET 10 and a Swashbuckle operation filter on .NET 8. The generated operations describe the applicable `If-Match`, `If-None-Match`, `ETag`, and conditional response codes.

## Development

```bash
dotnet restore ConcurrencyGuard.slnx
dotnet build ConcurrencyGuard.slnx --configuration Release --no-restore
dotnet test tests/ConcurrencyGuard.Tests/ConcurrencyGuard.Tests.csproj --configuration Release --no-restore
dotnet pack ConcurrencyGuard.Pack.slnx --configuration Release --no-restore
```

Set `CONCURRENCYGUARD_SQLSERVER` to a SQL Server connection string without `Database` to run the real SQL Server integration tests. They create and delete a uniquely named database. See the [sample application](https://github.com/ranouf/ConcurrencyGuard/tree/main/samples/ConcurrencyGuard.Sample) for a runnable setup and the [release procedure](https://github.com/ranouf/ConcurrencyGuard/blob/main/docs/RELEASING.md) for package maintainers. Report issues through the [GitHub issue tracker](https://github.com/ranouf/ConcurrencyGuard/issues).
