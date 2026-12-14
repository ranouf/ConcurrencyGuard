# ConcurrencyGuard

ConcurrencyGuard adds EF Core optimistic concurrency and HTTP ETags to ASP.NET Core applications on .NET 8 and .NET 10. For SQL Server, mapped entities implementing the empty `IConcurrencyEntity` marker receive a shadow `RowVersion` unless an explicit concurrency token already exists. No base class or CLR `RowVersion` property is required.

The source is a preview implementation. NuGet publication is manual.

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

`MyGuardInterceptor` implements `IConcurrencyGuardInterceptor` or derives from the no-op `ConcurrencyGuardInterceptor` base class. One scoped instance receives `OnRequestAsync`, `OnSavingChanges` or `OnSavingChangesAsync`, `OnResponseAsync`, and `OnConflictAsync` as applicable. The save callbacks also run for background saves; HTTP callbacks only run for guarded endpoints. Callback contexts are read-only snapshots. They cannot change the selected token, suppress an EF write, or turn off `If-Match` validation. An exception thrown by an observer propagates and can abort the operation; keep response observers free of fallible external writes because the database may already be committed.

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

On GET/HEAD, the attribute reads `Product`'s current token from the EF Core change tracker and adds `ETag` to the response. It works with `Ok(product)`, `Ok(dto)`, or `Ok()`; the DTO does not need a token property. A matching `If-None-Match` returns 304. On PUT/PATCH/DELETE, the same attribute requires the client's `If-Match`: missing returns 428, stale returns 412, and malformed returns 400. EF Core also checks the original token atomically in its SQL update. A transformed PUT does not emit a new ETag automatically.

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

`AsNoTracking()`, detached entities, and SQL projections do not leave a trustworthy shadow value in the change tracker. In those cases, include the token in the query with `EF.Property<byte[]>(entity, "RowVersion")` and explicitly call the scoped `IETagAssociation.Associate(dto, token)` before returning the DTO. This adds no hidden query and does not expose `RowVersion` in JSON. A response without a tracked resource or an associated token fails rather than inventing an ETag.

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

Set `CONCURRENCYGUARD_SQLSERVER` to a SQL Server connection string without `Database` to run the real SQL Server integration test. It creates and deletes a uniquely named database. See the [architecture proposal](docs/ARCHITECTURE_PROPOSAL.md), [ADRs](docs/adr), and [release procedure](docs/RELEASING.md).
