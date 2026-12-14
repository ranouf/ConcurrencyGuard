# ADR 0001: Marker and shadow RowVersion convention

Status: Accepted; initial implementation and real SQL Server tests completed on EF Core 8 and 10.

## Context

The required entity contract is `public class Product : IConcurrencyEntity` with no CLR version property and no base class. EF Core can hold a shadow property value in the change tracker and map a SQL Server `rowversion` column.

## Decision

`IConcurrencyEntity` is empty. A model-finalizing EF Core convention scans mapped marker entities. For SQL Server, it adds a shadow `byte[]` `RowVersion` configured like `Property<byte[]>("RowVersion").IsRowVersion()` only when no suitable explicit concurrency token exists. It uses convention builders so `[Timestamp]`, fluent configuration, and existing CLR or shadow tokens retain precedence. An incompatible explicit `RowVersion` configuration produces an error. Multiple explicit tokens are preserved and require a declared HTTP token policy.

The convention must work at design time and across multiple DbContexts. `IConventionSetPlugin` must be installed in EF Core's internal service provider through a supported options integration; application DI registration alone is insufficient. Independent design-time factories must use the same option, and compiled models must include the convention's result. A generated EF migration must create the SQL Server `rowversion` column. Initial automatic support covers ordinary mapped entities with simple primary keys. Owned types, TPT/TPC, and table splitting require separate tests before support is claimed. Other providers require their own explicit token strategy. No entity or migration hand-edit is needed for the SQL Server default.

## Verification and limits

Test final model metadata, migrations generated and applied through `dotnet ef`, pending model changes, actual SQL Server schema, and existing CLR/custom token mappings. A marker on an unmapped type does not map it automatically. A shadow value does not survive an untracked or detached query result.

References: [EF Core model conventions](https://learn.microsoft.com/en-us/ef/core/modeling/bulk-configuration), [shadow properties](https://learn.microsoft.com/en-us/ef/core/modeling/shadow-properties), [optimistic concurrency](https://learn.microsoft.com/en-us/ef/core/saving/concurrency).
