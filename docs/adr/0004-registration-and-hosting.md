# ADR 0004: Registration and hosting integration

Status: Accepted; approved two-call registration implemented and tested on EF Core 8 and 10.

## Context

The approved normal registration calls `builder.Services.AddConcurrencyGuard<ApplicationDbContext>()` and `options.UseConcurrencyGuard(services)` inside the application's existing `AddDbContext` callback. It must preserve the provider and existing options. Controllers and Minimal APIs use distinct filter pipelines. An `IExceptionHandler` registration does not activate exception middleware by itself.

## Decision

Use the same two-call form on EF Core 8 and 10. `AddConcurrencyGuard<TContext>` registers request services, MVC filters, and a hosted startup validator. The existing `AddDbContext` options callback calls `options.UseConcurrencyGuard(services)`. This installs one options extension and one scoped interceptor, even if called repeatedly. Startup validation fails if the runtime options call is missing. Independent design-time factories call parameterless `UseConcurrencyGuard()` for the model convention; using that model-only overload at runtime does not satisfy startup validation. The rejected second-`AddDbContext` strategy and EF Core 10 `ConfigureDbContext` experiment remain recorded in the [prototype report](../../experiments/EfRegistrationPoc/RESULTS.md).

An optional `AddConcurrencyGuard<TContext>(options => options.AddInterceptor<TObserver>())` overload registers observation-only hooks. The observer is scoped and resolved once per DI scope, so HTTP and EF callbacks share its state. Registration is associated with one DbContext type, deduplicated, and rejects a pre-registered singleton or transient observer. The no-op base class allows overriding only selected callbacks. Read-only snapshots do not expose EF mutation or interception results. Observer exceptions are not swallowed; a response hook can run after a database commit, so external audit writes there must not be assumed atomic with the save.

Install the convention in EF Core's internal service provider through a public options extension and convention-set plugin. Register each context's EF components idempotently and shared HTTP services once. A request-scoped precondition holds target context and resource identity. The interceptor does not capture request state in a long-lived instance. Initial support is scoped `AddDbContext`; pooling and pooled factories are deferred until state isolation is proven. `AddDbContextFactory` and manual context creation need separate validation.

Register MVC filters so they activate only for `[ConcurrencyETag(typeof(Entity))]`. Minimal API endpoint filters require explicit `.WithConcurrencyETag<TContext, TEntity>()` attachment; mere DI registration or handler attributes do not attach a Minimal API filter. Native result methods remain supported independently of their response values when a resource is explicitly selected. Do not install a global exception handler that changes unrelated endpoints. Use scoped MVC/endpoint handling for package-specific errors, with an optional `IExceptionHandler` adapter for hosts that already call `UseExceptionHandler()`.

## Verification

The isolated [registration prototype](../../experiments/EfRegistrationPoc/Program.cs) demonstrated the EF Core 8 composition limit. The implementation test suite now runs on actual .NET 8 and 10 runtimes with EF Core 8 and 10, including a disposable SQL Server 2022 container. It verifies shadow and CLR rowversion mapping, migration operations, generated tokens, SQL-level concurrent-update rejection, native MVC/Minimal API results, DTO projection limits, multiple contexts, and background saves. Compiled models and context pooling remain unverified.

References: [EF Core DbContext configuration](https://learn.microsoft.com/en-us/ef/core/dbcontext-configuration/), [EF Core model conventions](https://learn.microsoft.com/en-us/ef/core/modeling/bulk-configuration), [EF Core interceptors](https://learn.microsoft.com/en-us/ef/core/logging-events-diagnostics/interceptors), [ASP.NET Core Minimal API filters](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/min-api-filters), [ASP.NET Core error handling](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/error-handling).
