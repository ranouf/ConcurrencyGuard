# ConcurrencyGuard

ConcurrencyGuard adds EF Core optimistic concurrency and HTTP ETags to ASP.NET Core applications on .NET 8 and .NET 10. For SQL Server, mapped entities implementing the empty `IConcurrencyEntity` marker receive a shadow `RowVersion` unless an explicit concurrency token already exists. No base class or CLR `RowVersion` property is required.

## Install

Most applications need `ConcurrencyGuard.AspNetCore` and the EF Core SQL Server provider:

```bash
dotnet add package ConcurrencyGuard.AspNetCore --version 0.1.0-preview.1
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

On GET/HEAD, the attribute reads `Product`'s current token from the EF Core change tracker and adds `ETag` to the response. It works with `Ok(product)`, `Ok(dto)`, or `Ok()`; the DTO does not need a token property. A matching `If-None-Match` returns 304. Send the returned `ETag` unchanged as `If-Match` on PUT/PATCH/DELETE: missing returns 428, stale returns 412, and malformed returns 400. EF Core also checks the original token atomically in its SQL update. After a successful update, GET again for the refreshed token. PUT/PATCH/DELETE do not emit a new ETag automatically. A successful POST can emit one for a single tracked resource.

The route parameter `id`, when present, must match the tracked entity's simple primary key. Otherwise, exactly one entity of the declared type must be tracked. Missing or ambiguous resources fail clearly; ConcurrencyGuard makes no hidden database query. Set `ContextType` on the attribute when more than one guarded DbContext is registered.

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
