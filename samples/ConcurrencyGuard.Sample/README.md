# Sample application

Set `ConnectionStrings__Products` to a SQL Server connection string. Install `dotnet-ef` if needed, then generate and apply a migration for the chosen target framework:

```bash
dotnet ef migrations add InitialCreate --project samples/ConcurrencyGuard.Sample --framework net10.0
dotnet ef database update --project samples/ConcurrencyGuard.Sample --framework net10.0
dotnet run --project samples/ConcurrencyGuard.Sample --framework net10.0
```

The generated migration should contain a SQL Server `rowversion` column for `Product`, even though the class has no `RowVersion` CLR property. GET `/products/{id}` returns an ETag. PUT with `If-Match` applies an atomic optimistic concurrency check; GET again to receive the refreshed tag.
