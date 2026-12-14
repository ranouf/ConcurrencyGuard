# ConcurrencyGuard architecture proposal

Status: approved architecture; preview implementation underway. The developer approved the same two-call registration for .NET 8 and 10.

## Required developer experience

```csharp
public interface IConcurrencyEntity
{
}

public class Product : IConcurrencyEntity
{
    public Guid Id { get; set; }

    public string Name { get; set; }
}

builder.Services.AddConcurrencyGuard<ApplicationDbContext>();
builder.Services.AddDbContext<ApplicationDbContext>((services, options) =>
    options.UseSqlServer(connectionString).UseConcurrencyGuard(services));
```

The interface is a marker. Entities need neither a CLR `RowVersion` property nor a custom base class. `AddConcurrencyGuard<TContext>()` registers HTTP services; `UseConcurrencyGuard(services)` installs the EF convention and interceptor in the host's existing `AddDbContext` callback. This two-call form is identical on EF Core 8 and 10 and does not invoke `ConfigureDbContext`. Repeated calls are idempotent; host startup fails if the options call is missing. An independent design-time factory calls parameterless `UseConcurrencyGuard()` to install the model convention only. Minimal API endpoint filters still require endpoint attachment. See [ADR 0004](adr/0004-registration-and-hosting.md).

```csharp
[HttpGet("{id}")]
[GenerateETag]
public async Task<IActionResult> Get(Guid id)
{
    var product = await db.Products.FindAsync(id);

    if (product is null)
        return NotFound();

    return Ok(product);
}
```

Native ASP.NET Core result methods stay unchanged. For a tracked `Product`, the result filter reads its EF Core shadow token through `EntityEntry`, without changing the JSON body. Controllers, managers, and repositories require no concurrency-specific calls for the tracked-entity path.

## Scope and package boundaries

| Package | Responsibility | Dependencies |
| --- | --- | --- |
| `ConcurrencyGuard.Core` | Typed token serialization, ETag parsing, comparison, and validation results | BCL only |
| `ConcurrencyGuard.EntityFrameworkCore` | Marker, model convention, EF metadata/token resolver, SaveChanges interceptor | Core, EF Core 8/10 |
| `ConcurrencyGuard.AspNetCore` | Minimal registration, request scope, native result handling, controller/Minimal API filters, ProblemDetails | Core, EF integration, ASP.NET Core shared framework |
| `ConcurrencyGuard.OpenApi` | Describe only opted-in endpoints | ASP.NET Core, native OpenAPI on .NET 10 or Swashbuckle on .NET 8 |
| `ConcurrencyGuard.AutoMapper` | Associate a tracked entity's EF token with a mapped marker DTO | ASP.NET Core, AutoMapper |

The HTTP layer must not query a database implicitly. The EF layer must not call `SaveChanges` or retry conflicts. It consumes a precondition abstraction from Core, not `HttpContext`. A tracked original token already participates in EF Core's atomic SQL check; the interceptor only changes `OriginalValue` when a trustworthy explicitly supplied token must be applied.

## Proposed public API

```csharp
// Core
ETag tag = ETag.Parse(headerValue);
string value = tokenCodec.Encode(token); // byte[], Guid, long, or string
bool matches = ETagComparer.StrongEquals(expected, current);

// The normal application flow uses the approved two-call registration and native results.
builder.Services.AddConcurrencyGuard<ApplicationDbContext>();
builder.Services.AddDbContext<ApplicationDbContext>((services, options) =>
    options.UseSqlServer(connectionString).UseConcurrencyGuard(services));
app.MapGet("/products/{id}", GetProduct).WithETag();
app.MapPut("/products/{id}", UpdateProduct).RequireETag();

// Fallback for projections, detached results, or ambiguous resources only:
return Results.Extensions.WithETag(dto, verifiedToken);
```

Controller attributes supply endpoint metadata. The action does not manually associate a token when it returns a tracked entity. The marker cannot describe shadow values or multiple concurrency tokens; those are resolved from EF Core metadata. API names beyond the required marker, registration, and `[GenerateETag]` contract remain illustrative.

## EF Core convention and migrations

Discover all *mapped* entity types whose CLR type implements `IConcurrencyEntity`; the marker does not cause arbitrary CLR types to be mapped. On SQL Server, if no suitable explicit concurrency token exists, add a shadow `byte[]` property named `RowVersion` and configure it equivalently to `Property<byte[]>("RowVersion").IsRowVersion()`. The final EF model must make ordinary migrations generate the SQL Server `rowversion` column, without migration patching.

Use a model-finalizing convention and convention builders, which preserve EF Core's configuration-source precedence. Respect an existing CLR `[Timestamp]`/`IsRowVersion()` property or an explicitly configured concurrency token, including a custom name; do not add another token or override that mapping. An existing `RowVersion` with incompatible explicit configuration is a configuration error, never a reason to replace it. Multiple explicit concurrency tokens remain untouched; the HTTP representation needs an explicit composite-token policy before one ETag can represent them.

The convention must be available at design time and run once per model, including models for multiple DbContexts. `IConventionSetPlugin` belongs to EF Core's internal service provider; registration in application DI alone does not prove that EF will use it. A supported options extension or equivalent must install it. An independent `IDesignTimeDbContextFactory` must opt into the same configuration, for example through `UseConcurrencyGuard()`. Compiled models must contain the convention's result. Initially support ordinary mapped entities with a simple primary key; owned types, TPT/TPC hierarchies, and table splitting need separate validation. Non-SQL Server providers require an explicit application-managed strategy rather than an attempted SQL Server rowversion mapping.

## Request and SaveChanges flow

1. Parse `If-Match` once into a request-scoped precondition context. Enforce a missing required header as 428 and malformed syntax as 400 where appropriate. Keep interceptor state scoped to the request/context, not in a singleton shared across requests.
2. In `SavingChanges` and `SavingChangesAsync`, inspect protected `Modified` and `Deleted` entries after accounting for change detection, including `AutoDetectChangesEnabled = false`. Discover token properties through EF metadata and read `entry.Property(tokenName).OriginalValue`. A tracked original value must be trustworthy; attaching a detached entity with a default shadow value does not restore its database token.
3. Identify the HTTP resource independently of the header value, using endpoint metadata and, when needed, the entity type plus a route key. Never choose the target because its token happens to match the header. Compare the incoming ETag strongly against the target's original token. A stale value yields 412 before SQL is sent. An accepted tracked token normally needs no `OriginalValue` rewrite; an explicit detached-token strategy must set a verified expected value before saving.
4. EF Core must include the original token in the UPDATE/DELETE `WHERE` condition. A race after the in-memory comparison still fails atomically in SQL. Classify the failed entries at the EF concurrency-exception hook and translate to 412 only if the evaluated HTTP precondition belongs to the failed resource. An unrelated entry's conflict remains an application error.
5. After a successful save, use the refreshed database-generated `CurrentValue` for an outgoing ETag when HTTP method semantics and the response representation permit it. Never reuse the incoming token.

One HTTP `If-Match` protects one selected resource, not every modified entity. A single modified entry is sufficient only if endpoint identity confirms it is the target. Multiple protected entries or DbContexts require explicit resource association; otherwise fail closed before writing. A new entity has no existing-token `If-Match` check. `If-Match: *` is an existence precondition, not a version match, and a subsequent EF concurrency conflict must not automatically be described as a failed version precondition. Background operations without an HTTP request do not require a header and keep native EF concurrency behavior.

The first version supports one effective protected `SaveChanges` per HTTP mutation. A second protected save in the same request, a no-op update, or an endpoint that returns success without evaluating its required precondition must fail clearly; the library cannot retroactively roll back already committed writes or external effects. An external transaction's eventual commit is not guaranteed by `SavedChanges`. `ExecuteUpdate`, `ExecuteDelete`, direct SQL, third-party bulk writes, and unregistered DbContexts remain outside SaveChanges interception. DbContext pooling is deferred until request-state isolation is proven. The interceptor does not retry, overwrite, call SaveChanges, or make hidden database queries.

## Automatic response ETags and tracking limits

For `Ok(product)` and equivalent native results, the result filter locates the exact returned instance in tracked entries of the registered DbContext and reads its mapped token through `EntityEntry`. After SaveChanges, it uses the refreshed token when HTTP method semantics allow it. It emits an ETag only for a successful eligible response with a present, unambiguous token; matching `If-None-Match` on GET/HEAD may yield 304. A 404 or error response gets no token. An arbitrary custom `IResult` that writes the response without exposing its value is outside automatic extraction.

| Response source | Automatic ETag | Required behavior |
| --- | --- | --- |
| Tracked marker entity returned directly | Yes, if one matching tracked entry and suitable token | Read the EF entry's current token |
| Same entity after SaveChanges | Conditional on method and result | Read the refreshed token only when HTTP permits a validator |
| `AsNoTracking()` entity | No | Use a tracking query or explicitly project and associate the token |
| AutoMapper mapped DTO | With the optional tracked-source mapping action | Configure `AfterMap`, use the request DI scope, and mark the DTO; untracked sources require explicit projection and association |
| `ProjectTo()` or manual DTO projection | No by default | Include the token in the projection and associate it explicitly |
| Detached entity | No by default | Supply a verified token explicitly |
| Several matching entries or contexts | No | Configure resource/context association; fail closed for a required ETag |

Shadow values are held by EF's change tracker and cannot be recovered from a detached object, `AsNoTracking()`, or `AsNoTrackingWithIdentityResolution()` result. Do not attach a returned object to reconstruct a lost token. DTOs need not expose the token in JSON. If `[GenerateETag]` promises a token but none can be resolved, report a clear configuration error; never guess, silently omit, or issue a hidden SELECT. An automatic `NoContent` ETag requires an unambiguous saved resource and valid HTTP method semantics. Explicit association is a documented fallback for these cases, not a requirement for the tracked-entity happy path.

RFC 9110 section 9.3.4 forbids a validator in a successful PUT response unless the request representation was stored without transformation and the validator reflects that new representation. An ordinary PUT from an update DTO does not establish this. Therefore automatic response ETags after PUT are off by default, even if the database has a refreshed RowVersion; a GET can retrieve it. Explicit PUT opt-in requires the application to assert the RFC conditions. GET/HEAD ETags still require the rowversion to represent the selected HTTP representation, not merely a database row.

`If-Match` uses strong comparison; `If-None-Match` uses weak comparison. Parsing must cover quoted values, lists, wildcard, and malformed syntax. Preconditions follow RFC 9110 ordering and preserve normal authorization/not-found behavior. Missing required `If-Match` returns 428, a failed supplied precondition returns 412, and an unchanged GET/HEAD returns 304. Only conflicts tied to an evaluated HTTP precondition become HTTP 412; unrelated `DbUpdateConcurrencyException` instances remain application errors. ProblemDetails is configurable and contains no entity, SQL, or raw token data. Registration must not change unrelated endpoints. `IExceptionHandler` alone is not active without `UseExceptionHandler`; controller and endpoint filters may handle the scoped errors, with an optional adapter for hosts already using that middleware.

## Compatibility

| Target | EF Core package | ASP.NET Core | SQL Server tests |
| --- | --- | --- | --- |
| `net8.0` | 8.x | 8.x | Shadow/CLR RowVersion and application-managed token |
| `net10.0` | 10.x | 10.x | Shadow/CLR RowVersion and application-managed token |

The EF package uses framework-conditional EF Core dependencies, while the Core package stays independent. The approved explicit options callback works on both targets. Optional OpenAPI and AutoMapper adapters are implemented. NuGet packages build locally, but no package has been published.

## Technical risks and decisions

1. A RowVersion is only a strong HTTP validator when it changes whenever the selected representation changes. Projections, related entities, localization, and content negotiation may need a representation-specific token.
2. Detached entities, no-tracking queries, DTOs, and multiple concurrency properties cannot safely supply a token automatically. These paths need explicit token association or a clearly diagnosed configuration error.
3. `ExecuteUpdate` and `ExecuteDelete` bypass ordinary change tracking and need separate documented handling or an explicit exclusion.
4. SQL Server RowVersion behavior must be verified against real SQL Server in Testcontainers; EF Core InMemory is insufficient.
5. A fixed EF Core 8 dependency may cause version conflicts in EF Core 10 hosts. Multi-targeting and separate dependency groups need pack and consumer tests.
6. HTTP conditional behavior must preserve normal 404/authorization semantics and use the RFC precedence rules.
7. The approved two-call registration must install the EF convention, interceptor, and MVC filters. Minimal API endpoint filters require endpoint or route-group attachment; an attribute or DI registration alone does not attach them. The preview handles its own conditional-request errors in these filters; a global `IExceptionHandler` adapter remains optional future work.
8. An EF Core model convention installed through an options extension must be present in migrations design time and compatible with compiled models. Scoped `AddDbContext` is the initial target; pooling and factory-created contexts need separate validation.
9. An AutoMapper DTO marker does not preserve a shadow value. Tracked entity-to-DTO `Map` can associate the source token with an explicit mapping action; `ProjectTo` and no-tracking sources require an explicit token projection and association.
10. One protected SaveChanges per request, no-op mutations, multiple contexts, wildcard preconditions, and external transactions need explicit failure semantics so the library does not claim protection it did not provide.

## Required integration evidence

Real SQL Server tests using Testcontainers must cover marker discovery, shadow property configuration, generated/applicable migrations and schema, design-time/runtime model parity, existing CLR RowVersion compatibility, successful and stale updates, concurrent updates, the SQL-level token predicate, automatic GET and eligible post-save ETags, no-tracking limitations, AutoMapper and DTO/`ProjectTo` mapping, detached entities, multiple modified entities, multiple DbContexts, background operations, and update/delete races. Assert that token resolution issues no hidden SELECT. WebApplicationFactory tests must cover native `Ok(product)`, controllers and Minimal APIs, 304, 400, 412, 428, 404, ProblemDetails, unrelated database errors, no-op updates, missing SaveChanges, successive saves, wildcard `If-Match`, transformed PUT without an outgoing ETag, and concurrent request isolation. Include synchronous and asynchronous SaveChanges, change detection disabled, cancellation, and transaction paths.

## CI, release, and GitHub setup adapted from HealthPulse

- PR and `main` validation: restore, format, Release build, unit and WebApplicationFactory tests, SQL Server Testcontainers tests, coverage, pack/validation, and upload TRX, coverage, `.nupkg`, and `.snupkg` artifacts.
- Release: manual `workflow_dispatch` for an existing validated tag, version check, full tests, deterministic pack, GitHub Release artifacts, then a separately authorized NuGet.org publish job. Never publish on every push to `main`.
- Use NuGet trusted publishing with OIDC and `NuGet/login`, scoped to this repository and release workflow; no stored API key. GitHub Packages publishing, if desired, uses `GITHUB_TOKEN` with package write permission.
- Pin action versions, minimize permissions per job, protect `main`, require PR validation and review, disable automatic merge, enable private vulnerability reporting, and document release recovery.
- Package metadata: MIT, README, icon, repository URL, SourceLink, symbols, XML docs, deterministic builds, package validation, and initial version `0.1.0-preview.1`.

HealthPulse's commit-count versioning and automatic publication do not fit the requested Semantic Versioning preview and explicit NuGet authorization. Use an explicit version/tag and changelog instead. Existing HealthPulse UI and application code is outside this repository's scope.

## Implementation roadmap

1. Repository scaffold, shared build settings, contribution/security docs, CI, and release workflow in a nonpublishing state.
2. Core token codecs and RFC 9110 ETag parser/comparer with unit tests.
3. Real SQL Server, migration operations, runtime/design-time model configuration, HTTP scope isolation, and missing-options startup validation are covered by the initial test suite on EF Core 8/10. Compiled models remain untested.
4. EF metadata resolver and SaveChanges interceptor with atomic SQL Server concurrency tests.
5. Controller native-result filters, tracked response ETags, and conditional requests.
6. Minimal API integration with equivalent behavior and a verified registration hook.
7. ProblemDetails, configuration overrides, logging, metrics, and explicit association for DTO/no-tracking paths.
8. Native OpenAPI integration, optional Swashbuckle support, and real SQL Server race tests.
9. Controllers and Minimal API samples, Docker Compose, HTTP files, Angular guide, and user documentation.
10. NuGet package validation, trusted publisher setup, release dry run, and authorized publication.

Each increment should be a focused PR. No PR should auto-merge, and no package should publish without explicit authorization.

## Architecture decision records

- [ADR 0001: Marker and shadow RowVersion convention](adr/0001-marker-shadow-rowversion.md)
- [ADR 0002: Request preconditions and atomic saves](adr/0002-request-preconditions-and-saves.md)
- [ADR 0003: Response ETags and tracking limits](adr/0003-response-etags-and-tracking.md)
- [ADR 0004: Registration and hosting integration](adr/0004-registration-and-hosting.md)
