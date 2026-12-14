# ConcurrencyGuard

ConcurrencyGuard adds EF Core optimistic concurrency and HTTP ETags to ASP.NET Core applications. It targets .NET 8 and .NET 10. The SQL Server convention gives mapped entities implementing `IConcurrencyEntity` a shadow `RowVersion` when they have no existing concurrency token.

The current source is a preview implementation. Package publication is intentionally manual.

## Registration

Install `ConcurrencyGuard.AspNetCore`, then use the same registration on both targets:

```csharp
using ConcurrencyGuard.AspNetCore;
using ConcurrencyGuard.EntityFrameworkCore;

builder.Services.AddConcurrencyGuard<ApplicationDbContext>();

builder.Services.AddDbContext<ApplicationDbContext>((services, options) =>
    options.UseSqlServer(connectionString)
           .UseConcurrencyGuard(services));
```

The options call is idempotent. Ordinary `AddDbContext` scoped lifetimes are supported. Independent design-time factories must configure `UseConcurrencyGuard` and provide the required services. Context pooling and factory-created contexts are not yet supported.

## Entity and controller

```csharp
public class Product : IConcurrencyEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

[HttpGet("{id}")]
[GenerateETag]
public async Task<IActionResult> Get(Guid id)
{
    var product = await db.Products.FindAsync(id);
    return product is null ? NotFound() : Ok(product);
}

[HttpPut("{id}")]
[RequireETag(typeof(Product))]
public async Task<IActionResult> Put(Guid id, UpdateProduct input)
{
    var product = await db.Products.FindAsync(id);
    if (product is null) return NotFound();
    product.Name = input.Name;
    await db.SaveChangesAsync();
    return NoContent();
}
```

`RequireETag` identifies the resource using the entity type and a route key named `id` by default. The interceptor compares `If-Match` to the original mapped EF Core token. EF Core still includes that token in the SQL update predicate, closing the race after the in-memory check. Missing `If-Match` returns 428, a stale value returns 412, and a malformed field returns 400. A successful PUT does not automatically emit an ETag.

Existing CLR `RowVersion` or explicitly configured concurrency tokens are preserved. A migration is needed for newly marked SQL Server entities. Multiple explicit tokens require an application-specific representation strategy.

## Minimal APIs

```csharp
app.MapGet("/products/{id}", async (Guid id, ApplicationDbContext db) =>
{
    var product = await db.Products.FindAsync(id);
    return product is null ? Results.NotFound() : Results.Ok(product);
}).WithETag<ApplicationDbContext>();

app.MapPut("/products/{id}", UpdateProduct)
   .RequireETag<ApplicationDbContext, Product>();
```

Minimal API filters must be attached to the relevant endpoints. Registration alone does not attach them.

## OpenAPI

The optional `ConcurrencyGuard.OpenApi` package documents only endpoints using `[GenerateETag]`, `[RequireETag]`, `.WithETag()`, or `.RequireETag()`. Call `builder.Services.AddConcurrencyGuardOpenApi()`. On .NET 10 it registers an ASP.NET Core OpenAPI operation transformer; on .NET 8 it registers a Swashbuckle operation filter, so also configure your Swagger document and middleware. Generated operations describe `If-Match`, `If-None-Match`, `ETag`, and conditional response codes where applicable.

## Token availability and limits

Automatic response ETags require the exact returned entity instance to be tracked by the registered `DbContext`. `AsNoTracking()`, AutoMapper, `ProjectTo()`, manual DTO projections, and detached entities do not retain an EF shadow value merely by implementing `IConcurrencyEntity`. `[GenerateETag]` fails clearly for these responses rather than querying the database or inventing a token. Use a tracked query for the automatic entity path. For a DTO projection, include the token with `EF.Property<byte[]>(entity, "RowVersion")` and call the scoped `IETagAssociation.Associate(dto, token)` before returning `Ok(dto)`. This uses the exact DTO instance and adds no implicit query.

### AutoMapper DTOs

Install the optional `ConcurrencyGuard.AutoMapper` package. A DTO may implement the same empty marker interface; it needs no `RowVersion` property. Register the mapping action and add it to the entity-to-DTO map:

```csharp
using ConcurrencyGuard.AutoMapper;

builder.Services.AddConcurrencyGuard<ApplicationDbContext>();
builder.Services.AddConcurrencyGuardAutoMapper();
builder.Services.AddDbContext<ApplicationDbContext>((services, options) =>
    options.UseSqlServer(connectionString).UseConcurrencyGuard(services));

// In the AutoMapper profile:
CreateMap<Product, ProductDto>()
    .AfterMap<ConcurrencyGuardMappingAction<Product, ProductDto, ApplicationDbContext>>();
```

The map must run inside the HTTP request scope with AutoMapper's DI-backed service construction. When mapping a **tracked** `Product`, the action reads its current EF Core token and associates the resulting DTO with that request's ETag. `return Ok(mapper.Map<ProductDto>(product));` then works with `[GenerateETag]`. It works after `SaveChanges` with the refreshed token. Mapping an untracked or detached source fails clearly. `ProjectTo()` runs in SQL and does not execute `AfterMap`; project the token explicitly and associate the DTO. The DTO marker alone does not enable ETag generation.

For an incoming DTO, map it onto the **tracked** entity loaded by the controller or repository. `[RequireETag(typeof(Product))]` and the SaveChanges interceptor validate `If-Match` against the entity's original token, then EF Core checks it again in SQL. The DTO requires neither a token property nor a special mapping action. The action is only for outgoing entity-to-DTO mappings.

One protected `SaveChanges` and one mapped entity with a simple primary key are supported per HTTP mutation. Multiple modified marker entities fail before writing. Background operations without an HTTP precondition retain EF Core's normal optimistic concurrency behavior. `ExecuteUpdate`, `ExecuteDelete`, raw SQL, bulk writes, context pooling, and detached updates are outside the automatic interception path.

The `RowVersion` is an HTTP validator only when it changes whenever the selected representation changes. Related data, localization, and projections may need a different validator.

## Development

```bash
dotnet restore ConcurrencyGuard.slnx
dotnet build ConcurrencyGuard.slnx --configuration Release --no-restore
dotnet test tests/ConcurrencyGuard.Tests/ConcurrencyGuard.Tests.csproj --configuration Release --no-restore
dotnet pack ConcurrencyGuard.Pack.slnx --configuration Release --no-restore
```

Set `CONCURRENCYGUARD_SQLSERVER` to a SQL Server connection string without `Database` to run the real SQL Server test. It creates and deletes its own uniquely named database. Without that variable, the database test does not run.

See the [architecture proposal](docs/ARCHITECTURE_PROPOSAL.md) and [ADRs](docs/adr) for the full contract and remaining validation work.

Release steps are in [docs/RELEASING.md](docs/RELEASING.md).
