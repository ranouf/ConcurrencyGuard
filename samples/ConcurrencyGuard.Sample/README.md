# Sample application

This application shows a tracked `Product` with a SQL Server shadow rowversion, controller ETags, and an observation interceptor. Set `ConnectionStrings__Products` to a SQL Server connection string. Install `dotnet-ef` if needed, then generate and apply a migration for the chosen target framework:

```bash
dotnet ef migrations add InitialCreate --project samples/ConcurrencyGuard.Sample --framework net10.0
dotnet ef database update --project samples/ConcurrencyGuard.Sample --framework net10.0
dotnet run --project samples/ConcurrencyGuard.Sample --framework net10.0
```

The generated migration contains a SQL Server `rowversion` column for `Product`, even though the class has no `RowVersion` CLR property. GET `/products/{id}` returns an `ETag` header. Send that value in the `If-Match` header on PUT. GET again after a successful update to receive the refreshed tag.

`Program.cs` registers `LoggingConcurrencyInterceptor` with `AddInterceptor<T>()`. Its implementation logs the request, save, response, and conflict callbacks. You can use the same pattern for `MyGuardInterceptor` in your application; see the [consumer guide](../../README.md#optional-observation-interceptor) for a standalone class example and callback behavior.
