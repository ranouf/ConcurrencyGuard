# EF registration proof of concept: partial results

Date: 2026-12-13. This experiment is isolated from the production ConcurrencyGuard implementation.

## Setup and commands

- SDK: 10.0.405, pinned by `global.json`. The host also has 11.0.100.
- Targets: `net8.0` and `net10.0`.
- EF Core provider: SQLite 8.0.34 / 10.0.16. EF Core Design 8.0.11 / 10.0.16 is referenced but the `dotnet-ef` CLI is unavailable.
- Restore used cached NuGet packages because `https://api.nuget.org/v3/index.json` was unreachable:

```powershell
dotnet restore EfRegistrationPoc.csproj --source "$env:USERPROFILE\.nuget\packages" --verbosity quiet
dotnet run --framework net8.0 --no-restore --verbosity quiet
dotnet run --framework net10.0 --no-restore --verbosity quiet
dotnet ef --version
docker version --format '{{.Server.Version}}'
```

The offline restore emitted NU1603 warnings for unavailable exact SQLitePCLRaw transitive versions and selected cached newer versions. Both target builds and runs completed. The executable checks expected failures as well as successes and sets a nonzero exit code for an unexpected outcome.

## Executed results

| Registration | EF Core 8 | EF Core 10 |
| --- | --- | --- |
| Second `AddDbContext<T>()` from the guard, before host registration | Failed: no database provider configured | Not needed |
| Second `AddDbContext<T>()` from the guard, after host registration | Failed: shadow `RowVersion` absent | Not needed |
| `AddConcurrencyGuard<T>()` plus host `UseConcurrencyGuard(services)`, guard first | Passed | Not needed |
| `AddConcurrencyGuard<T>()` plus host `UseConcurrencyGuard(services)`, guard after | Passed | Not needed |
| `AddConcurrencyGuard<T>()` using `ConfigureDbContext<T>()`, guard first or after | Not available | Both passed |

The rejected EF Core 8 strategy called `AddDbContext<TContext>` again within the guard registration. The passing fallback makes `AddConcurrencyGuard<TContext>` register services only and installs the `IDbContextOptionsExtension`, `IConventionSetPlugin`, and interceptor inside the host's existing options callback. This works in both registration orders and does not replace the host's provider or connection string. The two failures show the second-`AddDbContext` composition strategy is unsafe; they do not establish that every conceivable one-line strategy is impossible. EF Core's [8.0.34 registration source](https://github.com/dotnet/efcore/blob/v8.0.34/src/EFCore/Extensions/EntityFrameworkServiceCollectionExtensions.cs) uses `TryAdd` for the generic options registration, explaining why the second callback did not compose in this experiment. The [public composition API](https://learn.microsoft.com/en-us/ef/core/dbcontext-configuration/) begins with EF Core 9.

The passing checks verify the SQLite provider and connection string, shadow-property metadata (`IsShadowProperty`, concurrency token, `ValueGenerated.OnAddOrUpdate`), respect for an existing explicitly configured token, execution of the guard and pre-existing interceptors during synchronous and asynchronous `SaveChanges` calls, idempotent repeated registration, a separate unmodified DbContext, and isolation of interceptor counters across two DI scopes. The saves had no pending entity changes; they prove interceptor invocation, not SQL write behavior.

## Unverified requirements and blockers

- SQL Server provider 8.x was not in the accessible local NuGet cache. Online NuGet restore produced no package before it was stopped after repeated waits. The prototype therefore uses SQLite and does **not** prove SQL Server rowversion mapping, generated migrations, SQL predicates, database-generated values, or concurrency exceptions.
- `dotnet ef` is not installed. None of the requested `dotnet ef dbcontext info`, `migrations add`, `migrations script`, `database update`, or `has-pending-model-changes` commands could be executed.
- The local Docker API denied access to the Docker Desktop Linux engine. No real SQL Server instance or Testcontainers test ran.
- Host-based design-time creation, an independent `IDesignTimeDbContextFactory`, compiled models, HTTP filters, actual concurrent requests, and concurrent database writes remain untested.

## Architectural recommendation

Use `ConfigureDbContext<TContext>` for the EF Core 10 target; its before/after composition passed this isolated test. For EF Core 8, register common services through `AddConcurrencyGuard<TContext>` and call `UseConcurrencyGuard(services)` in the host's existing options callback, regardless of call order. Add production startup validation that fails clearly when EF Core 8 hosts omit the options call; this validation is not implemented in the prototype. Do not claim SQL Server or migrations readiness until the remaining gates run with the real provider and CLI tool.

The EF Core 10 branch of this prototype is not idempotent when the host also calls `UseConcurrencyGuard(services)`: an exploratory run counted four guard interceptor invocations for two saves. Production code must either omit the extra options call on EF Core 10 or make the options extension/interceptor registration idempotent and test that combination.
